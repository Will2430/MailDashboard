using MailDashboard.Core.Applications;
using MailDashboard.Core.Sync;
using Microsoft.EntityFrameworkCore;

namespace MailDashboard.Web.Data;

/// <summary>Everything the app reads or writes about job applications. Every query is filtered by owner.</summary>
public sealed class ApplicationService(IDbContextFactory<ApplicationDbContext> dbFactory) : IApplicationStore
{
    public sealed record Board(List<JobApplication> Applications, List<ReviewItem> OpenReviews);

    public async Task<Board> ListAsync(string owner, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var apps = await db.Applications.AsNoTracking()
            .Where(a => a.Owner == owner)
            .Include(a => a.History.OrderBy(e => e.Mail.ReceivedAtUtc))
            .OrderByDescending(a => a.Progress.LastEmailUtc)
            .ToListAsync(ct);
        var reviews = await db.Reviews.AsNoTracking()
            .Where(r => r.Owner == owner && r.Status == ReviewStatus.Open)
            .Include(r => r.Suggested)
            .OrderByDescending(r => r.Mail.ReceivedAtUtc)
            .ToListAsync(ct);
        return new Board(apps, reviews);
    }

    /// <summary>Saves your posting link and notes. Returns false if the application isn't yours.</summary>
    public async Task<bool> SaveNotesAsync(int id, string owner, string? postingUrl, string? text, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var app = await db.Applications.FirstOrDefaultAsync(a => a.Id == id && a.Owner == owner, ct);
        if (app is null)
            return false;
        app.Notes.PostingUrl = string.IsNullOrWhiteSpace(postingUrl) ? null : postingUrl.Trim();
        app.Notes.Text = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Your answer to a "Needs review" item. Returns false if it isn't yours, is already done, or the choice doesn't fit it.</summary>
    public async Task<bool> ResolveAsync(int reviewId, string owner, ReviewChoice choice, CancellationToken ct = default)
    {
        var ok = false;
        await UpdateAsync(owner, book =>
        {
            if (book.Reviews.FirstOrDefault(r => r.Id == reviewId) is { } item)
                ok = ApplicationTracker.Resolve(book, item, choice);
        }, ct);
        return ok;
    }

    /// <summary>Ids of every email already looked at, so the Gmail source can skip downloading them.</summary>
    public async Task<HashSet<string>> GetSeenIdsAsync(string owner, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return [.. await db.SeenEmails.Where(s => s.Owner == owner).Select(s => s.MessageId).ToListAsync(ct)];
    }

    // ---- IApplicationStore, used by ApplicationProfile ----

    public async Task UpdateAsync(string owner, Action<ApplicationBook> change, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var apps = await db.Applications.Include(a => a.History).Where(a => a.Owner == owner).ToListAsync(ct);
        var reviews = await db.Reviews.Where(r => r.Owner == owner).ToListAsync(ct);
        var seen = await db.SeenEmails.Where(s => s.Owner == owner).Select(s => s.MessageId).ToListAsync(ct);
        var book = new ApplicationBook(apps, reviews, seen);

        change(book);

        // Brand-new rows were only added to plain lists, so EF has to be told about them. New history entries on
        // rows it loaded, and edits to those rows, it notices by itself when saving.
        db.Applications.AddRange(book.Applications.Where(a => a.Id == 0));
        db.Reviews.AddRange(book.Reviews.Where(r => r.Id == 0));
        db.SeenEmails.AddRange(book.NewlySeen.Select(id => new SeenEmail { Owner = owner, MessageId = id }));
        await db.SaveChangesAsync(ct);
    }
}
