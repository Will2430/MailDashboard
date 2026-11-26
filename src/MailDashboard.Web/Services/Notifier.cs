using MailDashboard.Core.Documents;

namespace MailDashboard.Web.Services;

/// <summary>What should happen outside the app after a decision (email the requester, push to the ERP...). Not decided yet.</summary>
public interface INotifier
{
    Task NotifyAsync(TrackedDocument doc, AuditEntry entry, CancellationToken ct);
}

/// <summary>Demo stand-in: only writes what it would have done to the log.</summary>
public sealed class LogNotifier(ILogger<LogNotifier> log) : INotifier
{
    public Task NotifyAsync(TrackedDocument doc, AuditEntry entry, CancellationToken ct)
    {
        log.LogInformation("Would notify {Vendor} <{From}>: {Type} {DocNumber} {Action} by {By}. Comment: {Comment}",
            doc.Extracted.Vendor, doc.Source.From, doc.Extracted.Type, doc.Extracted.DocNumber, entry.Action, entry.By, entry.Comment ?? "-");

        // This is to satisfy an async task return signature when the method has no actual async work to perform, e.g. no 'async/await' keyword is used. Nevertheless we still use 'Task' as part of the method 
        // signature in the interface, as even if the current print to terminal are strictly sync, a EmailNotifier implementing this interface nedes to have the same method signature, and will most likely be 
        // async.
        return Task.CompletedTask;
    }
}
