// Writes fake business emails (.eml files with PDF attachments) into samples/, for the dashboard's Folder mode and the tests.
// Usage: dotnet run --project tools/MailDashboard.SampleGen [outputFolder]   (default: <repo>/samples)
using MimeKit;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

var output = args.Length > 0 ? args[0] : Path.Combine(FindRepoRoot(), "samples");
Directory.CreateDirectory(output);
foreach (var old in Directory.EnumerateFiles(output, "*.eml"))
    File.Delete(old);
var pdfFolder = Path.Combine(output, "pdfs");
Directory.CreateDirectory(pdfFolder);

var day = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.FromHours(8));
var samples = new List<Sample>
{
    // 01: everything says "invoice"; the PDF also mentions a PO number, which must not turn it into a PO.
    new("01-acme-invoice", "Acme Components", "billing@acme-components.example", "Invoice INV-2231 for October",
        "Hi, please find our invoice attached. Payment terms 30 days.",
        [Pdf("Acme_INV-2231.pdf", "TAX INVOICE", "Acme Components Sdn Bhd", "Invoice No: INV-2231", "PO No: PO-88123",
            "Date: 2026-11-02", "Spindle bearings x 40          4,200.00", "Subtotal: 4,200.00", "Tax: 320.00", "Grand Total: MYR 4,520.00")]),

    // 02: subject and file name are vague; only the PDF text says it's an invoice.
    new("02-bright-statement", "Bright Logistics", "accounts@brightlog.example", "Your monthly statement",
        "Statement for November attached.",
        [Pdf("statement_nov.pdf", "INVOICE", "Bright Logistics Pte Ltd", "Invoice No: BL-0977", "Freight charges, November", "Amount Due: USD 812.50")]),

    // 03: no attachment at all; the invoice details are in the email body.
    new("03-kopi-body-invoice", "Kopi Supplies", "sales@kopisupplies.example", "Invoice KS-118 - pantry restock",
        "Invoice No: KS-118\nCoffee beans 5kg, milk powder 2kg\nTotal: RM 236.40\nThank you!", []),

    // 04: a straightforward purchase order.
    new("04-northwind-po", "Northwind Trading", "orders@northwind.example", "Purchase Order PO-55012",
        "Please find attached our purchase order.",
        [Pdf("PO-55012.pdf", "PURCHASE ORDER", "Northwind Trading", "PO No: PO-55012", "Delivery: 2026-11-20",
            "Reader head fixtures x 3", "Total: SGD 15,300.00")]),

    // 05: forwarded mail; "order_7781" alone isn't enough, the PDF text decides.
    new("05-fwd-order", "Lim Mei Ling", "meiling@ourco.example", "Fwd: order confirmation",
        "FYI, see attached.",
        [Pdf("order_7781.pdf", "PURCHASE ORDER", "PO Number: 7781", "Cleanroom gloves 50 boxes", "Total Amount: MYR 9,870.00")]),

    // 06: a quotation.
    new("06-delta-quotation", "Delta Precision", "quotes@deltaprecision.example", "Quotation for spindle motors",
        "Dear buyer, our quotation is attached. Valid for 30 days.",
        [Pdf("Q-2026-114.pdf", "QUOTATION", "Delta Precision Engineering", "Quotation No: Q-2026-114",
            "Spindle motor SM-20 x 10", "Total: USD 3,450.00", "Valid until: 2026-12-02")]),

    // 07: a reply thread; only the file name "QT_5521" and the PDF give it away.
    new("07-evergreen-quote", "Evergreen Packaging", "hello@evergreenpack.example", "Re: your enquiry",
        "As discussed, attached.",
        [Pdf("QT_5521.pdf", "QUOTE", "Quote No: QT-5521", "Anti-static trays x 2000", "Grand Total: MYR 1,280.00")]),

    // 08: not business mail at all; should be skipped.
    new("08-newsletter", "Tech Weekly", "news@techweekly.example", "This week in tech",
        "Top stories: new laptops, faster chips, and a look at robots in factories.", []),

    // 09: a "scanned" invoice: the PDF has only drawn lines, no text, so it should be flagged Needs OCR.
    new("09-fajar-scan", "Fajar Printing", "admin@fajarprint.example", "Invoice (scanned copy)",
        "Sorry, our system is down, scanned copy attached.",
        [ScanPdf("scan_0012.pdf")]),

    // 10: one email, two different documents: each PDF must be classified on its own, not by the subject.
    new("10-orion-two-pdfs", "Orion Tools", "billing@oriontools.example", "Invoice and PO copy - order 4410",
        "Attached: our invoice and a copy of your PO for reference.",
        [Pdf("INV-4410.pdf", "INVOICE", "Invoice No: INV-4410", "PO No: PO-4410", "Total: MYR 2,000.00"),
         Pdf("PO-4410.pdf", "PURCHASE ORDER", "PO No: PO-4410", "Torque drivers x 4", "Total: MYR 2,000.00")]),
};

for (var i = 0; i < samples.Count; i++)
{
    var s = samples[i];
    var message = new MimeMessage();
    message.From.Add(new MailboxAddress(s.FromName, s.FromAddress));
    message.To.Add(new MailboxAddress("Demo User", "demo.user@ourco.example"));
    message.Subject = s.Subject;
    message.Date = day.AddHours(i * 5);
    message.MessageId = $"{s.Name}@maildash.example";

    var body = new BodyBuilder { TextBody = s.Body };
    foreach (var (fileName, bytes) in s.Pdfs)
        body.Attachments.Add(fileName, bytes, new ContentType("application", "pdf"));
    message.Body = body.ToMessageBody();

    var path = Path.Combine(output, s.Name + ".eml");
    await message.WriteToAsync(path);
    Console.WriteLine($"wrote {path}");

    // Loose copies, for attaching to real emails when testing Graph mode.
    foreach (var (fileName, bytes) in s.Pdfs)
        await File.WriteAllBytesAsync(Path.Combine(pdfFolder, fileName), bytes);
}

static (string, byte[]) Pdf(string fileName, params string[] lines)
{
    var builder = new PdfDocumentBuilder();
    var page = builder.AddPage(PageSize.A4);
    var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
    var regular = builder.AddStandard14Font(Standard14Font.Helvetica);
    var y = 780.0;
    for (var i = 0; i < lines.Length; i++)
    {
        page.AddText(lines[i], i == 0 ? 18 : 11, new PdfPoint(60, y), i == 0 ? bold : regular);
        y -= i == 0 ? 32 : 20;
    }
    return (fileName, builder.Build());
}

static (string, byte[]) ScanPdf(string fileName)
{
    var builder = new PdfDocumentBuilder();
    var page = builder.AddPage(PageSize.A4);
    // Grey bars where text would be on a real scan; there are no letters for a text reader to find.
    for (var y = 780; y > 500; y -= 22)
        page.DrawRectangle(new PdfPoint(60, y), 300 + (y % 7) * 20, 8, lineWidth: 1, fill: true);
    return (fileName, builder.Build());
}

static string FindRepoRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "MailDashboard.slnx")))
            return dir.FullName;
    throw new InvalidOperationException("Couldn't find MailDashboard.slnx; pass the output folder as an argument.");
}

record Sample(string Name, string FromName, string FromAddress, string Subject, string Body, (string FileName, byte[] Bytes)[] Pdfs);
