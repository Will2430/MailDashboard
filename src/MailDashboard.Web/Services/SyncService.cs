using Google.Apis.Auth.AspNetCore3;
using Google.Apis.Gmail.v1;
using Google.Apis.Services;
using MailDashboard.Core.Applications;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Sync;
using MailDashboard.Web.Data;
using MailDashboard.Web.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Graph;

namespace MailDashboard.Web.Services;

/// <summary>Signed in with Google but the "read your email" permission wasn't granted. /sync answers it by sending you back to Google.</summary>
public sealed class GmailPermissionMissingException(Exception inner) : Exception("Gmail read permission was not granted.", inner);

/// <summary>
/// Picks the mail source from "Mail:Source", what to do with the mail from "Mail:Profile" and how to read it from
/// "Mail:Ollama" for applications, then runs one sync for one user: in the background for applications, while you wait otherwise.
/// </summary>
public sealed class SyncService(DocumentService store, IDbContextFactory<ApplicationDbContext> applicationDb, SyncJobs jobs,
    IHttpClientFactory httpClients, IOptions<MailOptions> options, IWebHostEnvironment env, IServiceProvider services, SyncLog syncLog)
{
    /// <summary>Returns null when the sync was handed to the background worker; the board then shows its progress live.</summary>
    public async Task<SyncResult?> RunAsync(AppUser user, CancellationToken ct = default)
    {
        var job = await PrepareAsync(user, ct);
        // Graph gets its token from the request itself, and invoices are quick, so those still run while you wait.
        if (options.Value.TrackApplications && !options.Value.UseGraph)
        {
            if (!jobs.TryQueue(job))
                job.Owned?.Dispose(); // one is already running for you; its progress is on the board
            return null;
        }
        return await RunNowAsync(job, ct);
    }

    /// <summary>Runs the whole sync and waits for it. Used at startup in Folder mode.</summary>
    public async Task<SyncResult> RunNowAsync(AppUser user, CancellationToken ct = default) => await RunNowAsync(await PrepareAsync(user, ct), ct);

    private static async Task<SyncResult> RunNowAsync(SyncJob job, CancellationToken ct)
    {
        using (job.Owned)
        {
            var result = await job.MakeProfile(_ => { }).RunAsync(job.Source, job.Owner, job.Since, ct);
            var note = string.Join(" ", new[] { result.Note, job.SourceNote() }.Where(n => n is not null));
            return result with { Note = note.Length == 0 ? null : note };
        }
    }

    // Everything that needs the signed-in request (the Gmail credential, the user-scoped Graph client) happens here.
    // App user is populated in Program.cs when the service provider hooks it up as a service
    private async Task<SyncJob> PrepareAsync(AppUser user, CancellationToken ct)
    {
        /* - IOption interface defines a read-only .Value property, which since whoever implementing this interface should provide an implementation of Value, i.e. it's property needs to return an object of type
            TOptions, i.e. its how the fields needs to be accessed. However, this is obviously only applicable to an interface which actually exposes a .Value method.
           - IOptions<MailOptions> is a general composition, which tells the interface what type its Value property should return
           - Note that there is no provider explicitly implementing the IOptions interface, as it is instead taken care of by the ASP .NET Core's Options infrastructure (built in sets of classes and service that manages
            configuration objects). part of the Extensions.Options namespace
        */
        var o = options.Value;
        if (o.TrackApplications)
            syncLog.Write($"---- sync started: source {o.Source}, model {o.Ollama.Model}, look back {o.LookbackDays} days, max body {o.Ollama.MaxBodyChars} chars");
        // Built on the app-wide database factory, not a request-scoped service, because a background job outlives the request.
        var applications = new ApplicationService(applicationDb);
        IMailSource source;
        DateTimeOffset since;
        GmailService? gmail = null;
        GmailMailSource? gmailSource = null;
        if (o.UseGraph)
        {
            // Only exists in Graph mode, and only works inside a signed-in user's web request.
            source = new GraphMailSource(services.GetRequiredService<GraphServiceClient>(), o.MaxMessages);
            since = DateTimeOffset.UtcNow.AddDays(-o.LookbackDays);
        }
        else if (o.UseGmail)
        {
            // Same rule as Graph: the Google credential comes from the signed-in user's cookie, so only inside their request.
            // It's a short-lived access key (about an hour), which is enough for one background sync.
            var credential = await services.GetRequiredService<IGoogleAuthProvider>().GetCredentialAsync(cancellationToken: ct);
            gmail = new GmailService(new BaseClientService.Initializer { HttpClientInitializer = credential, ApplicationName = "MailDashboard" });
            // The skip list only exists for applications; the invoice profile has its own "already seen" keys.
            var skip = o.TrackApplications ? await applications.GetSeenIdsAsync(user.Owner, ct) : [];
            source = gmailSource = new GmailMailSource(gmail, o.GmailQuery, o.MaxMessages, skip, syncLog.Write);
            since = DateTimeOffset.UtcNow.AddDays(-o.LookbackDays);
        }
        else
        {
            source = new FolderMailSource(Path.GetFullPath(Path.Combine(env.ContentRootPath, o.FolderToRead)));
            since = DateTimeOffset.MinValue;
        }

        return new SyncJob(user.Owner, source, since,
            MakeProfile: progress => o.TrackApplications ? new ApplicationProfile(applications, MakeReader(o), progress) : new InvoiceProfile(store),
            SourceNote: () => gmailSource?.StoppedEarly,
            Owned: gmail);
    }

    // The one place to plug in a different reader later.
    private IApplicationReader MakeReader(MailOptions o) => new OllamaReader(httpClients.CreateClient("ollama"), o.Ollama, syncLog.Write);
}
