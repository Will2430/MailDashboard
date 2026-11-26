using MailDashboard.Core.Documents;
using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Recognition;

/// <summary>A document ready to save, plus the PDF it came from (null when it was read from the email body).</summary>
public sealed record IngestedDocument(TrackedDocument Document, MailAttachment? Pdf);

public static class Ingestor
{
    /// <summary>
    /// Turns one email into dashboard documents: one per PDF attachment. An email with no PDF becomes one document
    /// only if its subject/body is clearly an invoice, PO or quotation, so newsletters don't show up.
    /// </summary>
    public static IReadOnlyList<IngestedDocument> Ingest(MailItem mail, string owner)
    {
        var bodyFields = (DocType type) => FieldExtractor.Extract(mail.Subject + "\n" + mail.BodyText, type);
        var pdfs = mail.Attachments.Where(a => a.IsPdf).ToList();

        if (pdfs.Count == 0)
        {
            var type = DocClassifier.Classify(mail.Subject, mail.BodyText);
            return type == DocType.Unknown ? [] : [new IngestedDocument(Build(mail, owner, "", type, bodyFields(type), needsOcr: false), null)];
        }

        var result = new List<IngestedDocument>();
        foreach (var pdf in pdfs)
        {
            var read = PdfText.Read(pdf.Bytes);
            // File name and PDF text describe this attachment; the subject describes the whole email, so it goes last.
            var type = DocClassifier.Classify(pdf.FileName, read.Text, mail.Subject, mail.BodyText);
            var fields = FieldExtractor.Merge(FieldExtractor.Extract(read.Text, type), bodyFields(type));
            result.Add(new IngestedDocument(Build(mail, owner, pdf.FileName, type, fields, read.NeedsOcr), pdf));
        }
        return result;
    }

    private static TrackedDocument Build(MailItem mail, string owner, string attachmentName, DocType type, ExtractedFields fields, bool needsOcr) => new()
    {
        Source = new DocSource
        {
            Owner = owner,
            MessageId = mail.MessageId,
            AttachmentName = attachmentName,
            From = mail.From,
            FromName = mail.FromName,
            Subject = mail.Subject,
            ReceivedAtUtc = mail.ReceivedAt.UtcDateTime,
            WebLink = mail.WebLink,
        },
        Extracted = new DocExtracted
        {
            Type = type,
            Vendor = FieldExtractor.VendorFrom(mail.From, mail.FromName),
            DocNumber = fields.DocNumber,
            RefPoNumber = fields.RefPoNumber,
            Amount = fields.Amount,
            Currency = fields.Currency,
            NeedsOcr = needsOcr,
        },
    };
}
