using System.Net;
using System.Text.RegularExpressions;

namespace MailDashboard.Core.Mail;

/// <summary>Turns an HTML email body into plain text, keeping paragraph breaks and each link next to its words, so a reader sees the email's layout.</summary>
public static partial class HtmlText
{
    public static string ToPlain(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";

        var text = DropBlocks().Replace(html, "");
        // Keep each link next to its words ("Kubernetes Engineer [https://...]"): the role is often the link to its posting.
        text = Links().Replace(text, m => Tags().Replace(m.Groups["t"].Value, "").Trim() is { Length: > 0 } words ? $"{words} [{m.Groups["u"].Value}]" : "");
        text = LineBreaks().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tags().Replace(text, ""));
        // HTML often uses non-breaking spaces between words; treat them as normal spaces.
        text = text.Replace(' ', ' ');
        return BlankLines().Replace(text, "\n").Trim();
    }

    [GeneratedRegex(@"<(style|script|head)\b.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DropBlocks();

    [GeneratedRegex(@"<a\b[^>]*?href\s*=\s*[""'](?<u>https?://[^""']+)[""'][^>]*>(?<t>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Links();

    [GeneratedRegex(@"<br\s*/?>|</(p|div|tr|td|li|h\d)>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t]*\n\s*")]
    private static partial Regex BlankLines();
}
