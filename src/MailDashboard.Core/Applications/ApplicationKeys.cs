using System.Text.RegularExpressions;

namespace MailDashboard.Core.Applications;

/// <summary>
/// Normalised names for "is this the same application?" matching, whatever reader produced the names.
/// Example: "Capgemini Group" and "Capgemini" both become "capgemini".
/// </summary>
public static partial class ApplicationKeys
{
    // Trailing words that don't tell companies apart.
    private static readonly HashSet<string> CompanySuffixes =
        ["group", "sdn", "bhd", "berhad", "pte", "ltd", "limited", "inc", "llc", "corp", "corporation", "plc", "co", "company", "gmbh", "pvt"];

    /// <summary>Lowercase, punctuation and legal suffixes removed: "Stronium Sdn. Bhd." -> "stronium".</summary>
    public static string Company(string company)
    {
        // [^1] notataion is [-1] equivalent in Python, checks whether the word has any suffixes, and therefore removes it. Join('', words) combines all remaining element in the list with a whitespace in between.
        var words = Words(company);
        while (words.Count > 1 && CompanySuffixes.Contains(words[^1]))
            words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    public static string Role(string role) => string.Join(' ', Words(role));

    // The input string is like Stronium .Sdn Bhd, so first make it lower case and splits it by the whitespace, and into individual words put into a list. ["stronium", "sdn", "bhd"]
    private static List<string> Words(string s) =>
        NonWord().Replace(s.ToLowerInvariant(), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();


    // This regex meant replacing anything that isnt a Unicode Letter, number or an ampersand, with a whihtespace.
    [GeneratedRegex(@"[^\p{L}\p{N}&]+")]
    private static partial Regex NonWord();
}
