using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Applications;

/// <summary>
/// Reads one email into an ApplicationRead, or null when it isn't about an application. This is the plug-in point:
/// OllamaReader today; another model or service later only has to implement this, and the tracker, database and
/// board downstream stay the same.
/// </summary>
public interface IApplicationReader
{
    Task<ApplicationRead?> ReadAsync(MailItem mail, CancellationToken ct);
}
