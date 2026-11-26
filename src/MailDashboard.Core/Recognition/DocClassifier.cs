using System.Text.RegularExpressions;
using MailDashboard.Core.Documents;

namespace MailDashboard.Core.Recognition;

public static partial class DocClassifier
{

    // An array of tuples
    private static readonly (DocType Type, Regex Pattern)[] Rules =
    [
        (DocType.Invoice, InvoicePattern()),
        (DocType.PurchaseOrder, PurchaseOrderPattern()),
        (DocType.Quotation, QuotationPattern()),
    ];

    /// <summary>
    /// Looks at each text in the order given (most specific first, e.g. file name, then PDF text, then subject)
    /// and returns the first type found. Inside one text the keyword that appears earliest wins, because the
    /// title sits at the top: an invoice saying "INVOICE ... PO No: 88123" stays an invoice.
    /// </summary>
    public static DocType Classify(params string?[] textsInPriorityOrder)
    {
        foreach (var raw in textsInPriorityOrder)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            // "INV_2231.pdf" -> "INV 2231 pdf", so word rules also work on file names.
            // Seperators is a regex of _, hypens -, periods., and if matches any one of the character, replaces them with whitespace.
            var text = Separators().Replace(raw, " ");
            var best = Rules

                /* - Creates a new tuple for each Rule, x is a var declared to hold the result the previous operation returns 
                   - LINQ (Language Integrated Query) is a standardized data querying toolkit that .NET offers, works across in memory objects, Database, and other queryable data. */

                .Select(r => (r.Type, Match: r.Pattern.Match(text)))
                .Where(x => x.Match.Success)
                .OrderBy(x => x.Match.Index)
                .FirstOrDefault();
            if (best.Match is not null)
                return best.Type;
        }
        return DocType.Unknown;
    }

    [GeneratedRegex(@"\b(tax\s+)?invoice\b|\binv\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex InvoicePattern();

    [GeneratedRegex(@"\bpurchase\s+order\b|\bp\s?o\s*(no|number|#)|\bpo\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex PurchaseOrderPattern();

    [GeneratedRegex(@"\bquotation\b|\bquote\b|\bq(t|uo)\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex QuotationPattern();

    [GeneratedRegex(@"[_\-.]+")]
    private static partial Regex Separators();
}
