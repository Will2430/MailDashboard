using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Tests;

/// <summary>HTML-only emails (Capgemini, Horizontal Talent, Amazon) are turned into the plain text a reader sees.</summary>
public class HtmlTextTests
{
    [Fact]
    public void Keeps_paragraphs_and_links_next_to_their_words_and_drops_styles_and_image_links()
    {
        var html = "<style>a{color:red}</style><p>Thank you for applying to the position: " +
                   "<a href=\"https://t.example/click?u=1&amp;x=2\">Kubernetes Engineer</a>&nbsp;&ndash; Job ID 8476</p>" +
                   "<p><a href=\"https://t.example/logo\"><img src=\"l.png\"></a>Best,<br>Team</p>";

        Assert.Equal("Thank you for applying to the position: Kubernetes Engineer [https://t.example/click?u=1&x=2] – Job ID 8476\nBest,\nTeam",
            HtmlText.ToPlain(html));
    }

    [Fact]
    public void Empty_html_is_empty_text() => Assert.Equal("", HtmlText.ToPlain(null));
}
