using System.Net;
using System.Text;
using System.Text.Json;
using MailDashboard.Core.Applications;
using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Tests;

/// <summary>The Ollama reader against a fake HTTP server, so no model is needed to run these.</summary>
public class OllamaReaderTests
{
    private static readonly MailItem Guidewire = new("id", "talent@guidewire.example", "Guidewire", "Thank you for your application",
        DateTimeOffset.UnixEpoch,
        "We received your application for Automation Infrastructure Engineer [https://jobs.example/1?track=abc].\nSimilar jobs: https://jobs.example/2",
        null, []);

    private static (OllamaReader Reader, FakeOllama Server) Make(object? answer = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        var server = new FakeOllama(answer, status);
        return (new OllamaReader(new HttpClient(server), new OllamaSettings()), server);
    }

    private static object Answer(string stage = "applied", string company = "Guidewire Software",
        string role = "Automation Infrastructure Engineer", int postingLink = 1, double confidence = 0.92, string quote = "We received your application") =>
        new { quote, stage, company, role, postingLink, confidence };

    [Fact]
    public async Task Model_answer_becomes_a_read_and_the_link_number_becomes_the_posting()
    {
        var (reader, server) = Make(Answer());
        var r = await reader.ReadAsync(Guidewire, default);

        Assert.NotNull(r);
        Assert.Equal(ApplicationStage.Applied, r.Stage);
        Assert.Equal("Guidewire Software", r.Company);
        Assert.Equal("Automation Infrastructure Engineer", r.Role);
        Assert.Equal("https://jobs.example/1?track=abc", r.PostingUrl); // the full link, though the model only saw "[link 1]"
        Assert.False(r.NeedsReview);
        Assert.Contains("[link 1]", server.LastUserMessage);
        Assert.Contains("[link 2]", server.LastUserMessage);
        Assert.DoesNotContain("https://", server.LastUserMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)] // a number the email doesn't have
    public async Task No_or_impossible_link_number_means_no_posting(int link) =>
        Assert.Null((await Make(Answer(postingLink: link)).Reader.ReadAsync(Guidewire, default))!.PostingUrl);

    [Fact]
    public async Task Low_confidence_goes_to_review_with_the_quote()
    {
        var r = await Make(Answer(stage: "rejected", role: "", confidence: 0.4, quote: "If you are not selected")).Reader.ReadAsync(Guidewire, default);
        Assert.True(r!.NeedsReview);
        Assert.Contains("If you are not selected", r.ReviewReason);
        Assert.Null(r.Role);
    }

    [Fact]
    public async Task Offer_or_none_means_no_stage_and_review()
    {
        var r = await Make(Answer(stage: "offer")).Reader.ReadAsync(Guidewire, default);
        Assert.Null(r!.Stage);
        Assert.True(r.NeedsReview);
    }

    [Fact]
    public async Task Not_an_application_is_ignored() =>
        Assert.Null(await Make(Answer(stage: "none")).Reader.ReadAsync(Guidewire, default));

    // The real-inbox bug: a yes/no field written first said "not an application" while the stage after it said "applied".
    [Fact]
    public async Task The_model_writes_the_quote_before_the_stage()
    {
        var (reader, server) = Make(Answer());
        await reader.ReadAsync(Guidewire, default);
        Assert.Equal(["quote", "stage"], server.FormatFields.Take(2));
        Assert.DoesNotContain("isApplication", server.FormatFields);
    }

    [Fact]
    public async Task Unreachable_server_stops_with_a_clear_error() =>
        await Assert.ThrowsAsync<OllamaUnavailableException>(() => Make(status: HttpStatusCode.ServiceUnavailable).Reader.ReadAsync(Guidewire, default));

    [Fact]
    public void Links_are_numbered_in_order_whether_bare_or_kept_by_HtmlText()
    {
        var (text, links) = OllamaReader.NumberLinks("Role [https://a.example/x] and https://b.example/y");
        Assert.Equal("Role [link 1] and [link 2]", text);
        Assert.Equal(["https://a.example/x", "https://b.example/y"], links);
    }

    /// <summary>Answers /api/chat like Ollama does: the model's JSON sits as a string inside message.content.</summary>
    private sealed class FakeOllama(object? answer, HttpStatusCode status) : HttpMessageHandler
    {
        public string LastUserMessage { get; private set; } = "";
        public List<string> FormatFields { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            LastUserMessage = sent.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            FormatFields.AddRange(sent.RootElement.GetProperty("format").GetProperty("properties").EnumerateObject().Select(p => p.Name));
            if (status != HttpStatusCode.OK)
                return new HttpResponseMessage(status);
            var reply = JsonSerializer.Serialize(new { message = new { role = "assistant", content = JsonSerializer.Serialize(answer) }, done = true });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }
}
