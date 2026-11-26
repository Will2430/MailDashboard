using System.Globalization;
using System.Text.RegularExpressions;
using MailDashboard.Core.Documents;

namespace MailDashboard.Core.Recognition;

public sealed record ExtractedFields(string? DocNumber, string? RefPoNumber, decimal? Amount, string? Currency);

public static partial class FieldExtractor
{
    // this creates a dictionary and tells it to use a case-insensitve string comparison for its 'keys', it's actually built into the constructor of dictionary, where it takes a IEquailityCompare<TKey> arg
    private static readonly Dictionary<string, string> CurrencyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RM"] = "MYR", ["S$"] = "SGD", ["$"] = "USD", ["US$"] = "USD",
    };

    /// <summary>Pulls the key fields out of document text with simple "label: value" rules.</summary>
    public static ExtractedFields Extract(string text, DocType type)
    {
        // The PO pattern is kept as a condition because an invoice may contain the PO its billed againts, and its check on every run regardless of doc type, i.e. if an invoice has both, the first PO search gets the
        // value
        var po = Value(PoNumberPattern(), text);
        var docNumber = type == DocType.PurchaseOrder ? po : Value(DocNumberPattern(), text);
        var (amount, currency) = Money(text);
        return new ExtractedFields(docNumber, type == DocType.PurchaseOrder ? null : po, amount, currency);
    }

    /// <summary>Fills any field the first text missed from the second (e.g. PDF first, then the email body).
    /// Amount and currency travel together, so a body's "USD" never gets glued onto a PDF's amount.</summary>
    public static ExtractedFields Merge(ExtractedFields first, ExtractedFields fallback)
    {
        var money = first.Amount is not null ? first : fallback;
        return new(first.DocNumber ?? fallback.DocNumber, first.RefPoNumber ?? fallback.RefPoNumber, money.Amount, money.Currency);
    }

    public static string VendorFrom(string fromAddress, string? fromName)
    {
        if (!string.IsNullOrWhiteSpace(fromName))
            return fromName.Trim();
        var at = fromAddress.IndexOf('@');

        // this extracts everything past @, ... continues until the end of the string, which happens only when there is no display name
        return at >= 0 ? fromAddress[(at + 1)..] : fromAddress;
    }

    private static string? Value(Regex pattern, string text)
    {
        var m = pattern.Match(text);
        return m.Success ? m.Groups["v"].Value : null;
    }

    private static (decimal?, string?) Money(string text)
    {
        // Prefer the most "final" label: a grand total beats a plain total. "Subtotal" never matches (\b before "total").
        foreach (var label in new[] { GrandTotalPattern(), AmountDuePattern(), TotalPattern() })
        {
            var m = label.Match(text);
            if (!m.Success)
                continue;

            /* - Languages usually throws for invalid input, but C# provides a non-throwing conversion method, which is just a bool.
               - NumberStyles defines the formatting that parser allows, with number e.g. decimal separators, signs, whitespace 
               - CultureInfo refers to how money are presented in diff regional setting, e.g. German's style formatting is like 1.234,5 (??) rather then the common 1,234.5, i.e. Invariant uses a consistent, culture
                independent formatting convention.
               - out means you're passing a variable into a method that is expected to assign a value to it.
            */
            if (!decimal.TryParse(m.Groups["amt"].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                continue;
            var cur = m.Groups["cur"].Success ? m.Groups["cur"].Value : m.Groups["cur2"].Success ? m.Groups["cur2"].Value : null;

            // C# and Java both doesn't interpret values as truthy or falsy, i.e. a '!' doesn't means a logical NOT but rather it expects a Boolean, unlike Python/JS, which can.
            // cur == null also works
            if (cur is null)

                // is { Success:true} is called a property pattern where C# allows u to check an object's property direclty instead of through the .Value notation, and the c after the pattern declares a variable
                // that refers to the matched object, and with .Value, the c was assigned its value.
                cur = CurrencyCodePattern().Match(text) is { Success: true } c ? c.Value : null;
            
            // toUpper() converts cur into Upper case
            return (amount, cur is null ? null : CurrencyAliases.GetValueOrDefault(cur, cur.ToUpperInvariant()));
        }
        return (null, null);
    }

    // The amount part, shared by the three labels: optional currency before, "4,520.00", optional currency after.
    // (?<name>pattern) allows you to name a regex pattern, which you can retrieve with .Value/.Success
    private const string AmountTail = @"[ \t]*[:\-]?[ \t]*(?:(?<cur>[A-Z]{3}|RM|S\$|US\$|\$)[ \t]*)?(?<amt>\d{1,3}(?:,\d{3})+(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)(?:[ \t]*(?<cur2>[A-Z]{3})\b)?";

    [GeneratedRegex(@"\bgrand[ \t]+total" + AmountTail, RegexOptions.IgnoreCase)]
    private static partial Regex GrandTotalPattern();

    [GeneratedRegex(@"\b(?:amount[ \t]+due|total[ \t]+amount|total[ \t]+due)" + AmountTail, RegexOptions.IgnoreCase)]
    private static partial Regex AmountDuePattern();

    [GeneratedRegex(@"\btotal" + AmountTail, RegexOptions.IgnoreCase)]
    private static partial Regex TotalPattern();

    [GeneratedRegex(@"\b(?:MYR|USD|SGD|EUR|GBP|CNY|JPY|THB)\b")]
    private static partial Regex CurrencyCodePattern();

    [GeneratedRegex(@"\b(?:invoice|quotation|quote)[ \t]*(?:no\.?|number|#)[ \t]*[:\-]?[ \t]*(?<v>[A-Z0-9][A-Z0-9\-/]*)", RegexOptions.IgnoreCase)]
    private static partial Regex DocNumberPattern();

    [GeneratedRegex(@"\b(?:purchase[ \t]+order|p\.?[ \t]?o\.?)[ \t]*(?:no\.?|number|#)[ \t]*[:\-]?[ \t]*(?<v>[A-Z0-9][A-Z0-9\-/]*)", RegexOptions.IgnoreCase)]
    private static partial Regex PoNumberPattern();
}
