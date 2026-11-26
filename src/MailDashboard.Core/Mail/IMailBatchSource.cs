namespace MailDashboard.Core.Mail;

/// <summary>
/// A mail source that can hand emails over a batch at a time (Gmail), so the first ones can be read and shown while
/// the rest are still downloading. Sources without it (folder, Graph) are treated as one big batch.
/// </summary>
public interface IMailBatchSource : IMailSource
{
    IAsyncEnumerable<IReadOnlyList<MailItem>> FetchBatchesAsync(DateTimeOffset since, CancellationToken ct);
}
