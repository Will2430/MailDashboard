namespace MailDashboard.Core.Mail;

/// <summary>One email, in the same shape whether it came from a .eml file or from Microsoft Graph.</summary>
public sealed record MailItem(
    string MessageId,
    string From,
    string? FromName,
    string Subject,
    DateTimeOffset ReceivedAt,
    string BodyText,
    string? WebLink,
    IReadOnlyList<MailAttachment> Attachments) ;

public sealed record MailAttachment(string FileName, string ContentType, byte[] Bytes)
{
    public bool IsPdf =>
        ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
        || FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Anything that can hand us emails: a folder of .eml files, a Graph mailbox, later maybe a shared mailbox.</summary>
public interface IMailSource
{
    Task<IReadOnlyList<MailItem>> FetchAsync(DateTimeOffset since, CancellationToken ct);
}
