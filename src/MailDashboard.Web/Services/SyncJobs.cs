using System.Collections.Concurrent;
using System.Threading.Channels;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Sync;

namespace MailDashboard.Web.Services;

/// <summary>
/// One sync to run in the background. Everything that needs the signed-in web request (the Gmail credential) is
/// already inside Source, so the job can run after that request has finished.
/// </summary>
public sealed record SyncJob(string Owner, IMailSource Source, DateTimeOffset Since, Func<Action<SyncResult>, IMailProfile> MakeProfile,
    Func<string?> SourceNote, IDisposable? Owned);

/// <summary>What the board shows for one person's latest background sync. Stopped = you pressed Stop, not a failure.</summary>
public sealed record SyncStatus(bool Running, SyncResult Totals, string? Error, bool Stopped = false);

/// <summary>
/// The queue of background syncs (an in-memory Channel; nothing needs to survive a restart, because the database
/// already records which emails were handled) plus each person's latest status, which the board listens to.
/// </summary>
public sealed class SyncJobs
{
    private readonly Channel<SyncJob> queue = Channel.CreateUnbounded<SyncJob>();
    private readonly ConcurrentDictionary<string, SyncStatus> status = new();
    // One stop switch per person's queued/running sync; Stop() flips it, the worker passes its token into the sync.
    private readonly ConcurrentDictionary<string, CancellationTokenSource> stops = new();

    /// <summary>Raised with the owner whenever their status changes, so their open board can reload.</summary>
    public event Action<string>? Changed;

    public ChannelReader<SyncJob> Reader => queue.Reader;

    public SyncStatus? StatusOf(string owner) => status.GetValueOrDefault(owner);

    /// <summary>False if this person already has a sync running: pressing the button twice shouldn't start two.</summary>
    public bool TryQueue(SyncJob job)
    {
        lock (status)
        {
            if (status.TryGetValue(job.Owner, out var current) && current.Running)
                return false;
            status[job.Owner] = new SyncStatus(true, new SyncResult(0, 0, 0), null);
            stops[job.Owner] = new CancellationTokenSource();
            queue.Writer.TryWrite(job);
        }
        Changed?.Invoke(job.Owner);
        return true;
    }

    /// <summary>Asks this person's sync to stop. Works while it's still queued too: it then stops as soon as it starts.</summary>
    public void Stop(string owner)
    {
        if (!stops.TryGetValue(owner, out var stop))
            return;
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { } // it finished in the same instant; nothing left to stop
    }

    /// <summary>The worker's half of Stop(): the token to run this person's sync with.</summary>
    public CancellationToken StopTokenOf(string owner) => stops.TryGetValue(owner, out var s) ? s.Token : CancellationToken.None;

    /// <summary>
    /// Called when the sync has finished either way. Only removes the switch that sync ran with: a new Sync now
    /// pressed in between already put its own switch here.
    /// </summary>
    public void Finished(string owner, CancellationToken ranWith)
    {
        if (stops.TryGetValue(owner, out var stop) && stop.Token == ranWith && stops.TryRemove(new(owner, stop)))
            stop.Dispose();
    }

    public void Report(string owner, SyncStatus s)
    {
        status[owner] = s;
        Changed?.Invoke(owner);
    }
}

/// <summary>Takes jobs off the queue one at a time (one at a time also keeps Gmail's per-minute quota calm).</summary>
public sealed class SyncWorker(SyncJobs jobs, ILogger<SyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in jobs.Reader.ReadAllAsync(stoppingToken))
        {
            // Either the server shutting down or this person's Stop button ends the sync.
            var userStop = jobs.StopTokenOf(job.Owner);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, userStop);
            try
            {
                var profile = job.MakeProfile(partial => jobs.Report(job.Owner, new SyncStatus(true, partial, null)));
                var result = await profile.RunAsync(job.Source, job.Owner, job.Since, stop.Token);
                var note = string.Join(" ", new[] { result.Note, job.SourceNote() }.Where(n => n is not null));
                jobs.Report(job.Owner, new SyncStatus(false, result with { Note = note.Length == 0 ? null : note }, null));
            }
            catch (OperationCanceledException) when (userStop.IsCancellationRequested)
            {
                jobs.Report(job.Owner, new SyncStatus(false, jobs.StatusOf(job.Owner)?.Totals ?? new SyncResult(0, 0, 0), null, Stopped: true));
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Background sync failed for {Owner}", job.Owner);
                var message = ex is GmailPermissionMissingException
                    ? "Gmail permission is missing. Use Sign out, sign in again, and tick \"Read your email\"."
                    : ex.Message;
                jobs.Report(job.Owner, new SyncStatus(false, jobs.StatusOf(job.Owner)?.Totals ?? new SyncResult(0, 0, 0), message));
            }
            finally
            {
                jobs.Finished(job.Owner, userStop);
                job.Owned?.Dispose();
            }
        }
    }
}
