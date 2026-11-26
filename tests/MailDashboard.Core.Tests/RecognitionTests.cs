using MailDashboard.Core.Documents;
using MailDashboard.Core.Recognition;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace MailDashboard.Core.Tests;

public class ClassifierTests
{

    /* - [Theory] - Multiple test cases, one test method, each InlineData supplies a separate set of arguments
       - => hands Xunit an action it can perform, e.g. when want to test for Assert.Throws for a null input: Assert.Throws<ArgumentNullException>(() => DocClassifer.Classify(null));, if we were to do Classify without
         =>, the exception would occur outside the assertion.
       - [MemberData] - Data stored in a property or method
       - [ClassData] - Data supplied by a separate class 
    */
    [Theory]
    [InlineData("Invoice INV-2231 for October", DocType.Invoice)]
    [InlineData("TAX INVOICE", DocType.Invoice)]
    [InlineData("Acme_INV-2231.pdf", DocType.Invoice)]
    [InlineData("Purchase Order PO-55012", DocType.PurchaseOrder)]
    [InlineData("PO-55012.pdf", DocType.PurchaseOrder)]
    [InlineData("Quotation for spindle motors", DocType.Quotation)]
    [InlineData("QT_5521.pdf", DocType.Quotation)]
    [InlineData("This week in tech", DocType.Unknown)]
    [InlineData("order_7781.pdf", DocType.Unknown)]
    [InlineData("PO Box 12, Penang", DocType.Unknown)]
    public void Classifies_single_text(string text, DocType expected) =>
        Assert.Equal(expected, DocClassifier.Classify(text));

    [Fact]
    public void Earliest_keyword_wins_inside_one_text() =>
        Assert.Equal(DocType.Invoice, DocClassifier.Classify("INVOICE\nInvoice No: X1\nPO No: PO-1\nas per your quote"));

    [Fact]
    public void Falls_through_to_later_texts_when_earlier_ones_say_nothing() =>
        Assert.Equal(DocType.Quotation, DocClassifier.Classify("scan.pdf", "", "Re: quotation"));
}

public class FieldExtractorTests
{
    [Fact]
    public void Reads_invoice_fields_and_prefers_grand_total_over_subtotal()
    {
        var f = FieldExtractor.Extract("TAX INVOICE\nInvoice No: INV-2231\nPO No: PO-88123\nSubtotal: 4,200.00\nGrand Total: MYR 4,520.00", DocType.Invoice);
        Assert.Equal("INV-2231", f.DocNumber);
        Assert.Equal("PO-88123", f.RefPoNumber);
        Assert.Equal(4520.00m, f.Amount);
        Assert.Equal("MYR", f.Currency);
    }

    [Fact]
    public void Po_number_becomes_the_document_number_for_a_po()
    {
        var f = FieldExtractor.Extract("PURCHASE ORDER\nPO Number: 7781\nTotal Amount: MYR 9,870.00", DocType.PurchaseOrder);
        Assert.Equal("7781", f.DocNumber);
        Assert.Null(f.RefPoNumber);
        Assert.Equal(9870m, f.Amount);
    }

    [Theory]
    [InlineData("Total: RM 236.40", 236.40, "MYR")]
    [InlineData("Amount Due: USD 812.50", 812.50, "USD")]
    [InlineData("Total: 1,000 SGD", 1000, "SGD")]
    [InlineData("Total: 55.00", 55.00, null)]
    public void Reads_amount_and_currency(string text, double amount, string? currency)
    {
        var f = FieldExtractor.Extract(text, DocType.Invoice);
        Assert.Equal((decimal)amount, f.Amount);
        Assert.Equal(currency, f.Currency);
    }

    [Fact]
    public void Merge_keeps_amount_and_currency_together()
    {
        var pdf = new ExtractedFields("INV-1", null, 10m, null);
        var body = new ExtractedFields(null, "PO-9", 99m, "USD");
        var merged = FieldExtractor.Merge(pdf, body);
        Assert.Equal(new ExtractedFields("INV-1", "PO-9", 10m, null), merged);
    }

    [Theory]
    [InlineData("billing@acme.example", "Acme Components", "Acme Components")]
    [InlineData("billing@acme.example", null, "acme.example")]
    public void Vendor_is_sender_name_or_domain(string from, string? name, string expected) =>
        Assert.Equal(expected, FieldExtractor.VendorFrom(from, name));
}

public class PdfTextTests
{
    [Fact]
    public void Digital_pdf_text_is_read_line_by_line()
    {
        var result = PdfText.Read(MakePdf("INVOICE", "Grand Total: MYR 4,520.00"));
        Assert.False(result.NeedsOcr);
        Assert.Contains("Grand Total: MYR 4,520.00", result.Text);
    }

    [Fact]
    public void Pdf_without_text_is_flagged_as_needing_ocr() =>
        Assert.True(PdfText.Read(MakePdf()).NeedsOcr);

    [Fact]
    public void Garbage_bytes_are_flagged_instead_of_crashing() =>
        Assert.True(PdfText.Read("not a pdf"u8.ToArray()).NeedsOcr);

    private static byte[] MakePdf(params string[] lines)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 0; i < lines.Length; i++)
            page.AddText(lines[i], 11, new PdfPoint(60, 780 - i * 20), font);
        if (lines.Length == 0)
            page.DrawLine(new PdfPoint(60, 700), new PdfPoint(400, 700));
        return builder.Build();
    }
}

public class DecisionRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 18, 3, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Approve_sets_decision_and_writes_history()
    {
        var doc = new TrackedDocument();
        var entry = DecisionRules.TryApply(doc, DecisionAction.Approve, "Alice", "  looks right ", Now);
        Assert.NotNull(entry);
        Assert.Equal(DocStatus.Approved, doc.Decision.Status);
        Assert.Equal("Alice", doc.Decision.By);
        Assert.Equal("looks right", doc.Decision.Comment);
        Assert.Single(doc.History);
    }

    [Fact]
    public void Cannot_decide_twice_but_can_reopen()
    {
        var doc = new TrackedDocument();
        DecisionRules.TryApply(doc, DecisionAction.Approve, "Alice", null, Now);
        Assert.Null(DecisionRules.TryApply(doc, DecisionAction.Reject, "Bob", null, Now));
        Assert.NotNull(DecisionRules.TryApply(doc, DecisionAction.Reopen, "Bob", "wrong amount", Now));
        Assert.Equal(DocStatus.Pending, doc.Decision.Status);
        Assert.Equal(2, doc.History.Count);
    }

    [Fact]
    public void Cannot_reopen_a_pending_document() =>
        Assert.Null(DecisionRules.TryApply(new TrackedDocument(), DecisionAction.Reopen, "Alice", null, Now));
}
