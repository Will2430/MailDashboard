using System.Security.Claims;
using MailDashboard.Core.Applications;
using Microsoft.Identity.Web;

namespace MailDashboard.Web.Services;

/// <summary>The "Mail" section of appsettings.json.</summary>
public sealed class MailOptions
{
    /// <summary>"Folder" = read samples/*.eml with no login. "Graph" = sign in with Microsoft and read your real inbox. "Gmail" = sign in with Google.</summary>
    public string Source { get; set; } = "Folder";

    /// <summary>"Invoices" = invoices/POs/quotations with Approve/Reject. "Applications" = job applications, one row per application.</summary>
    public string Profile { get; set; } = "Invoices";

    /// <summary>Folder mode. The Applications profile reads the "applications" folder inside it.</summary>
    public string SamplesFolder { get; set; } = "../../samples";

    /// <summary>Applications profile: the local model that reads each email.</summary>
    public OllamaSettings Ollama { get; set; } = new();

    /// <summary>
    /// Gmail mode only: a Gmail search that narrows the inbox first. It's the only filter before the model, and every
    /// email it lets through costs model time, so exclude known noise here (e.g. LinkedIn's job-alert sender).
    /// </summary>
    public string GmailQuery { get; set; } = "(application OR applying OR applied OR interview OR assessment OR \"regret to inform\" OR recruiter) -from:jobalerts-noreply@linkedin.com -from:match.indeed.com";
    /// <summary>Graph mode only: how far back to look in the inbox.</summary>
    public int LookbackDays { get; set; } = 30;
    /// <summary>Graph mode only: stop after this many emails per sync, so a huge inbox can't stall the page.</summary>
    public int MaxMessages { get; set; } = 200;

    public bool UseGraph => Source.Equals("Graph", StringComparison.OrdinalIgnoreCase);
    public bool UseGmail => Source.Equals("Gmail", StringComparison.OrdinalIgnoreCase);
    public bool UseFolder => !UseGraph && !UseGmail;
    public bool RequiresLogin => !UseFolder;
    public bool TrackApplications => Profile.Equals("Applications", StringComparison.OrdinalIgnoreCase);
    public string FolderToRead => TrackApplications ? Path.Combine(SamplesFolder, "applications") : SamplesFolder;
}

/// <summary>Who is looking at the dashboard. Owner decides which documents they see; DisplayName goes into the history.</summary>
public sealed record AppUser(string Owner, string DisplayName)
{
    private static readonly AppUser LocalDemo = new("local-demo", "Local demo user");

    public static AppUser From(ClaimsPrincipal principal, MailOptions options)
    {
        if (options.UseFolder)
            return LocalDemo;
        if (options.UseGmail)
        {
            // Google's "sub" claim (stored as NameIdentifier) is the account's permanent id, same idea as Microsoft's object id.
            var sub = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")
                ?? throw new InvalidOperationException("Signed-in Google user has no id claim.");
            return new AppUser(sub, principal.FindFirstValue("name") ?? principal.Identity?.Name ?? "Unknown user");
        }
        // The account's object id never changes, unlike the display name or even the email address.
        // "??" is the null-coalescing operator, which checks whether the left-hand value is null or not, if yes then use the right-hand expression
        var owner = principal.GetObjectId() ?? principal.GetHomeObjectId() ?? principal.Identity?.Name
            ?? throw new InvalidOperationException("Signed-in user has no id claim.");
        return new AppUser(owner, principal.GetDisplayName() ?? principal.Identity?.Name ?? "Unknown user");
    }
}
