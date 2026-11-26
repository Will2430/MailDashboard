using MailDashboard.Core.Documents;
using MailDashboard.Core.Recognition;
using MailDashboard.Core.Sync;
using MailDashboard.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace MailDashboard.Web.Data;

/// <summary>Everything the app reads or writes in the database. Every query is filtered by owner.</summary>]
public sealed class DocumentService(IDbContextFactory<MailDbContext> dbFactory, INotifier notifier) : IDocumentStore
{
    // .AsNoTracking disables the tracking mechanism because there is no need to track static documents, i.e. we are only retrieving the document to be displayed, with no plan of changes.
    public async Task<List<TrackedDocument>> ListAsync(string owner, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Documents.AsNoTracking()
            .Where(d => d.Source.Owner == owner)
            .Include(d => d.History.OrderBy(h => h.AtUtc))
            .OrderByDescending(d => d.Source.ReceivedAtUtc)
            .ToListAsync(ct);
    }

    /// <summary>Returns false if the document isn't yours or the action isn't allowed right now (e.g. already approved).</summary>
    
    /* - Task is a class used to represent an async operation, and it returns a value of type <T>, could be bool, string, int depending on the operation itself. 
     * - The application thread continues doing other operations whilst this task is being processed, until the result needed returns, then it can resume.
     
     * - CancellationToken is a mechanism to tell the async operation to stop what it's doing, e.g. when a user closes their browser whilst the app is still retrieving something from database, this token allows
     * the cancellation to be propagated to the database provider. BUT it doesnt guarantee rollback on the db operation ( but considering its atomic, e.g. commit or no all together)
     
     * - Like SpringData Mongo's MongoTemplate, DBcontext is a class offered by the EF core which maps C# classes to database tables, their biggest difference is how DBcontext tracks modification and changes inherently,
     * and MongoTemplate needs explicit saves, e.g. mongoTemaplate.save(), whilst the former doesn't 
     *  - 'using' is used because DBcontext object owns resources and internal tracking state that needs to be dispose of upon exiting scope, insteaf of hanging around unnecessarily.
    
     *  - Include is analogous to the JOIN clause, where since History is actually a list of entries from another table 'Audit Entry', Include() does something called 'Eager loading', which means retrieving the 
     *  related data immediately as part of the database query, instead of waiting for a request to access that data (its basically the opposite of 'Lazy Loading'). 
     *  - The SQL might look like:
     *          SELECT *
     *          FROM Documents d
     *          LEFT JOIN AuditEntry ae
     *              ON d.id = ae.trackdocid
     *          WHERE d.id = {id}

     *  - => is a lambda expression
     *  - FirstOrDefaultAsync retrives the first matching document, 'Default' refers to what happens when no result matches, e.g. null/0
    */
    public async Task<bool> DecideAsync(int id, AppUser user, DecisionAction action, string? comment, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var doc = await db.Documents.Include(d => d.History).FirstOrDefaultAsync(d => d.Id == id && d.Source.Owner == user.Owner, ct);
        if (doc is null)
            return false;

        var entry = DecisionRules.TryApply(doc, action, user.DisplayName, comment, DateTime.UtcNow);
        if (entry is null)
            return false;

        // This commits the tracked changes into the database, its conceptually the Begin -> Commit block. 
        // The ID field is automatically populated by EF when a new row is saved, EF then writes the number back into the C# object, which we used later?
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(doc, entry, ct);
        return true;
    }

    public async Task<StoredAttachment?> GetAttachmentAsync(int documentId, string owner, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var attachmentId = await db.Documents
            .Where(d => d.Id == documentId && d.Source.Owner == owner)
            .Select(d => d.AttachmentId)
            .FirstOrDefaultAsync(ct);
        return attachmentId is null ? null : await db.Attachments.FindAsync([attachmentId], ct);
    }

    // ---- IDocumentStore, used by SyncRunner ----

    public async Task<HashSet<DocKey>> GetKeysAsync(string owner, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var keys = await db.Documents.Where(d => d.Source.Owner == owner)
            .Select(d => new { d.Source.MessageId, d.Source.AttachmentName })
            .ToListAsync(ct);
        return keys.Select(k => new DocKey(owner, k.MessageId, k.AttachmentName)).ToHashSet();
    }

    // This function name is written my the perspective of the caller, SyncRunner, as it hands over a batch of IngestedDocument, consisting of the document + pdf as a whole rather then independent things.
    public async Task AddAsync(IReadOnlyList<IngestedDocument> documents, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        /* - Save the PDFs first so each document can point at its file's id.
           - (TrackedDocument, MailItem), retrieves record which has Pdf, and turns the results into a dictionary, with the IngestedDocument object as key, and the StoredAttachment as the value. 
           - We then add each of the entry's value (StoredAttachment) into the Attachments table, and save first such that StoreAttachement's Id field is populated. */
        var files = documents.Where(d => d.Pdf is not null)
            .ToDictionary(d => d, d => new StoredAttachment { FileName = d.Pdf!.FileName, ContentType = "application/pdf", Bytes = d.Pdf.Bytes });
        db.Attachments.AddRange(files.Values);
        await db.SaveChangesAsync(ct);


        /* - We then loop through each document record and for each of them, the file dictionary is used to find and assign the attachment's ID to the document's AttachmentId FK.
           -.Add() is used to persist the document itself as a tracked entity that EF Core commits when SaveChangesAsync is called. This explicity is needed because we created a new object, which by default
            EF core doesn't know/track it as an entity, unlike usual retrieved records, which in that case, EF Core does. */
        foreach (var d in documents)
        {
            if (files.TryGetValue(d, out var file))
                d.Document.AttachmentId = file.Id;
            db.Documents.Add(d.Document);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
