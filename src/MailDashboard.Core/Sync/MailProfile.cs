using System.Runtime.CompilerServices;
using System.Threading.Channels;
using MailDashboard.Core.Applications;
using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Sync;

/// <summary>
/// What a sync does with the emails it fetched. Chosen by the "Mail:Profile" setting. The swap sits here, not per email,
/// because the two profiles save differently: invoices only ever add rows, applications mostly update existing ones.
/// </summary>
public interface IMailProfile
{
    Task<SyncResult> RunAsync(IMailSource source, string owner, DateTimeOffset since, CancellationToken ct);
}

public sealed class InvoiceProfile(IDocumentStore store) : IMailProfile
{
    public Task<SyncResult> RunAsync(IMailSource source, string owner, DateTimeOffset since, CancellationToken ct) =>
        SyncRunner.RunAsync(source, store, owner, since, ct);
}

/// <summary>Where applications get saved. Loads one person's book, lets the change run on it, then saves what changed.</summary>
public interface IApplicationStore
{
    Task UpdateAsync(string owner, Action<ApplicationBook> change, CancellationToken ct);

    /// <summary>Ids of emails already looked at, so they're skipped before the (possibly slow) reader sees them.</summary>
    Task<HashSet<string>> GetSeenIdsAsync(string owner, CancellationToken ct);
}

// How a sync stays responsive, three parts working together:
//  - Downloader and reader run at the same time, joined by a Channel (a queue between two loops) that holds at most
//    2 batches. Without the cap a fast download would pile up hundreds of emails waiting for a slow CPU model.
//  - Reads are saved every FlushEvery emails, not at the end, so rows appear while the rest is still being read,
//    and a crash or rate limit halfway keeps everything done so far.
//  - progress is called after each save; the web app uses it to refresh the board live (see SyncJobs).
public sealed class ApplicationProfile(IApplicationStore store, IApplicationReader reader, Action<SyncResult>? progress = null) : IMailProfile
{
    private const int FlushEvery = 10;

    /// <summary>NewDocuments here counts emails that changed something: a new row, an updated row, or a review item.</summary>
    public async Task<SyncResult> RunAsync(IMailSource source, string owner, DateTimeOffset since, CancellationToken ct)
    {
        var known = await store.GetSeenIdsAsync(owner, ct);
        var totals = new SyncResult(0, 0, 0);
        var pending = new List<(MailItem Mail, ApplicationRead? Read)>();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var batches = Channel.CreateBounded<IReadOnlyList<MailItem>>(2);
        var downloader = Task.Run(async () =>
        {
            try
            {
                await foreach (var batch in BatchesOf(source, since, stop.Token))
                    await batches.Writer.WriteAsync(batch, stop.Token);
            }
            finally
            {
                batches.Writer.Complete();
            }
        }, stop.Token);

        try
        {
            await foreach (var batch in batches.Reader.ReadAllAsync(stop.Token))
            {
                totals = totals with { EmailsRead = totals.EmailsRead + batch.Count };
                foreach (var mail in batch)
                {
                    if (known.Contains(mail.MessageId))
                    {
                        totals = totals with { AlreadySeen = totals.AlreadySeen + 1 };
                        continue;
                    }
                    pending.Add((mail, await reader.ReadAsync(mail, stop.Token)));
                    if (pending.Count >= FlushEvery)
                        totals = await FlushAsync(owner, pending, totals, stop.Token);
                }
                totals = await FlushAsync(owner, pending, totals, stop.Token);
            }
        }
        catch
        {
            await stop.CancelAsync(); // so the downloader doesn't wait forever on a full queue
            // Keep the emails already read in this chunk (e.g. the model went away halfway, or you pressed Stop); the rest stay unread for next time.
            // CancellationToken.None: after a Stop, ct is already cancelled and would refuse this last save.
            if (pending.Count > 0)
                await FlushAsync(owner, pending, totals, CancellationToken.None);
            throw;
        }
        await downloader; // surfaces a download error, if there was one
        return totals;
    }

    private async Task<SyncResult> FlushAsync(string owner, List<(MailItem Mail, ApplicationRead? Read)> pending, SyncResult totals, CancellationToken ct)
    {
        if (pending.Count == 0)
            return totals;
        int changed = 0, seen = 0;
        await store.UpdateAsync(owner, book =>
        {
            // Oldest first within the chunk; across chunks the tracker doesn't mind order (stage only moves forward).
            foreach (var (mail, read) in pending.OrderBy(p => p.Mail.ReceivedAt))
            {
                var outcome = ApplicationTracker.Track(book, owner, mail, read);
                if (outcome == TrackOutcome.AlreadySeen)
                    seen++;
                else if (outcome != TrackOutcome.Ignored)
                    changed++;
            }
        }, ct);
        pending.Clear();
        totals = totals with { NewDocuments = totals.NewDocuments + changed, AlreadySeen = totals.AlreadySeen + seen };
        progress?.Invoke(totals);
        return totals;
    }

    private static async IAsyncEnumerable<IReadOnlyList<MailItem>> BatchesOf(IMailSource source, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (source is IMailBatchSource batched)
        {
            await foreach (var batch in batched.FetchBatchesAsync(since, ct))
                yield return batch;
        }
        else
            yield return await source.FetchAsync(since, ct);
    }
}
