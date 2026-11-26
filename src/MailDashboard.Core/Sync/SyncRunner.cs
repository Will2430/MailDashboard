using MailDashboard.Core.Documents;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Recognition;

namespace MailDashboard.Core.Sync;

/// <summary>Where documents get saved. The web app uses SQLite; tests use a plain list.</summary>
public interface IDocumentStore
{
    Task<HashSet<DocKey>> GetKeysAsync(string owner, CancellationToken ct);
    Task AddAsync(IReadOnlyList<IngestedDocument> documents, CancellationToken ct);
}

/// <summary>Note: anything else the person should know about this run, e.g. "Gmail's rate limit stopped it early".</summary>
public sealed record SyncResult(int EmailsRead, int NewDocuments, int AlreadySeen, string? Note = null);

public static class SyncRunner
{
    /// <summary>Fetch -> recognise -> save only what's new. Safe to run as often as you like.</summary>
    public static async Task<SyncResult> RunAsync(IMailSource source, IDocumentStore store, string owner, DateTimeOffset since, CancellationToken ct)
    {
        var mails = await source.FetchAsync(since, ct);
        var seen = await store.GetKeysAsync(owner, ct);

        var fresh = new List<IngestedDocument>();
        var alreadySeen = 0;

        // SelectMany flattens returned collections into a single list
        foreach (var doc in mails.SelectMany(m => Ingestor.Ingest(m, owner)))
        {
            // Add() returns false if the key was already there, which also catches the same PDF twice in one batch.
            if (seen.Add(doc.Document.Source.Key))
                fresh.Add(doc);
            else
                alreadySeen++;
        }

        if (fresh.Count > 0)
            await store.AddAsync(fresh, ct);
        return new SyncResult(mails.Count, fresh.Count, alreadySeen);
    }
}
