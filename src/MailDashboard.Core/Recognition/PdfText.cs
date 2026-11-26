using System.Text;
using UglyToad.PdfPig;

namespace MailDashboard.Core.Recognition;

public sealed record PdfReadResult(string Text, bool NeedsOcr);

public static class PdfText
{
    // A real invoice has hundreds of characters of text. A scanned page is just a picture, so it has close to none.
    private const int MinCharsForDigitalPdf = 20;

    /// <summary>Gets the text of every page, one line per row of words, so the field rules can read "Total: 4,520.00" as one line.</summary>
    public static PdfReadResult Read(byte[] pdfBytes)
    {
        var text = new StringBuilder();
        try
        {
            using var document = PdfDocument.Open(pdfBytes);
            foreach (var page in document.GetPages())
            {
                /* - Words sharing (roughly) the same height on the page belong to one line; PDF y grows upwards.
                   - A PDF page is processed through a coordinate plan, and each word has a bounding box, which contains coord info like leftmost/rightmost x & y. PDF coordinates generally have their origin on the 
                    bottom-left. 

                   - GetWords() return the collection of words found, each word containing info like (The word, It's box coord?, position on the page)
                   - GroupBy the relative height (/3 is just a heuristic (a pratical method to solve a problem when an exact/optimal solution is diffcult to find) to reduce the the positional diff for words to be
                    classified under the same coord bucket, however this doesnt guarantee exact grouping either, so we may a true distance based grouping instead, where we use the box's bottom with a self-defined 
                    reference line, and group words with a unit dif of less then 3 together.
                    - 'g' is the key created from GroupBy(), where LINQ produces group represented by IGrouping<TKey, TElement>, i.e. g is the key used to create the group
                    - Ordered in descending order because invoice line is usually higher on page, e.g. Invoice line on Y 700, whilst total is on 600

                    - PfdPig deosn't return the words in a left-to-right order, i.e. we need an OrderBy to sort the words by their leftmost horizontal coord in ascending order
                    - Select then picks out the Texts only, and then combining using spaces.
                */
                var lines = page.GetWords()
                    .GroupBy(w => Math.Round(w.BoundingBox.Bottom / 3))
                    .OrderByDescending(g => g.Key);
                foreach (var line in lines)
                    text.AppendLine(string.Join(' ', line.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)));
            }
        }
        catch (Exception)
        {
            // Broken or password-protected PDF: treat it like a scan, so a person looks at it.
            return new PdfReadResult("", NeedsOcr: true);
        }

        var result = text.ToString();

        // This counts the actual char (excluding whitespace) from the extracted text and evaluate it against the minChar defined, if the text is fewer then 20 visible characters, the pdf is flagged for OCR as
        // the doc may be a scanned pdf, which just contains an embedded ss of the original document, rather then an actual digital PDF which PdfPig can extract words from.
        var visibleChars = result.Count(c => !char.IsWhiteSpace(c));
        return new PdfReadResult(result, NeedsOcr: visibleChars < MinCharsForDigitalPdf);
    }
}
