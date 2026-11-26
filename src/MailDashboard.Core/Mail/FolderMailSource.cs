using MimeKit;

namespace MailDashboard.Core.Mail;

/// <summary>Reads saved .eml files from a folder. Lets the whole app run with no login and no real mailbox.</summary>


public sealed class FolderMailSource(string folder) : IMailSource
{
    public async Task<IReadOnlyList<MailItem>> FetchAsync(DateTimeOffset since, CancellationToken ct)
    {
        if (!Directory.Exists(folder))
            return [];

        var items = new List<MailItem>();
        
        foreach (var path in Directory.EnumerateFiles(folder, "*.eml").Order())
        {
            await using var stream = File.OpenRead(path);
            var message = await MimeMessage.LoadAsync(stream, ct);
            var item = ToMailItem(message, fallbackId: Path.GetFileName(path));
            if (item.ReceivedAt >= since)
                items.Add(item);
        }
        return items;
    }

    public static MailItem ToMailItem(MimeMessage message, string fallbackId)
    {
        // From is a list of addresses, Mailboxes flattent he list into individual people, with each item consisting of Name and Address, Null check through FirstOrDefault prevents it from breaking outright, which instead
        // turn an empty address into an empty string?
        var sender = message.From.Mailboxes.FirstOrDefault();
        var attachments = new List<MailAttachment>();

        // - MimePart refers to a section containing PDF attachment/multimedia content, MimeKit examines the MIME header for the Content-Type to determine what kind of MIME entity to construct, e.g. base64 for pdfs,
        // message (.emls) for forwarded email 
        // - OfType keeps only files that has real attachment, with actual content (text, PDF, image) and omits other e.g. forwarded email (MessagePart), or Multipart (A container holding multiple MIME entities)
        // - MemoryStream is a pipe backed by a growing chunk of RAM, rather then normal file backed stream for reading/writing to files. It's used here because DecodeTo only knows how to write to a MemoryStream, 
        // where it turns the base64 letters back into real PDF bytes, and toArray() copies that bytes out into an array.
        foreach (var part in message.Attachments.OfType<MimePart>())
        {
            using var buffer = new MemoryStream();
            part.Content?.DecodeTo(buffer);
            attachments.Add(new MailAttachment(part.FileName ?? "attachment", part.ContentType.MimeType, buffer.ToArray()));
        }

        return new MailItem(
            MessageId: string.IsNullOrWhiteSpace(message.MessageId) ? fallbackId : message.MessageId,
            From: sender?.Address ?? "",
            FromName: string.IsNullOrWhiteSpace(sender?.Name) ? null : sender!.Name,
            Subject: message.Subject ?? "",
            ReceivedAt: message.Date,
            // Some senders (e.g. Capgemini's HR system) send HTML only, so fall back to the HTML with its tags stripped.
            BodyText: message.TextBody ?? HtmlText.ToPlain(message.HtmlBody),
            WebLink: null,
            Attachments: attachments);
    }
}
