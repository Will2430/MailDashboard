using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Applications;

/// <summary>The "Mail:Ollama" settings group.</summary>
public sealed class OllamaSettings
{
    /// <summary>Where Ollama listens. With the Docker image and "-p 11434:11434", that's localhost.</summary>
    public string Url { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "qwen2.5:7b";
    /// <summary>Below this the email goes to "Needs review" instead of straight onto the board.</summary>
    public double MinConfidence { get; set; } = 0.7;
    /// <summary>Longer bodies are cut; the part that matters is near the top, and every character costs time on a CPU.</summary>
    public int MaxBodyChars { get; set; } = 1500;
}

/// <summary>Ollama couldn't be reached or answered nonsense. The sync stops; unread emails stay unread and are retried next time.</summary>
public sealed class OllamaUnavailableException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Asks a local model (Ollama) to read each email and fill in a fixed form about it.
/// log gets one line per email with the model's whole answer, so a missing row can be traced to "the model said no".
/// </summary>
public sealed partial class OllamaReader(HttpClient http, OllamaSettings settings, Action<string>? log = null) : IApplicationReader
{
    private const string Prompt = """
        You read one email from a job seeker's inbox and fill in a form about it, field by field in order.
        - quote: first, copy the exact sentence from the email that says what happened to a job application the
          reader already submitted. Empty if there is no such sentence. The quote **must** says something happened 
          to the reader's application, usually addressed to them ("your application", "we recieved..."), a sentence 
          denoting a inviting tone doesnt count ("application are now open", "apply now" ,etc) and should be treated as "none".

        - stage: what that sentence says happened. "applied" = application received or submitted. "assessment" = asked
          to do a test or assignment. "interview" = invited to, or scheduling, an interview. "rejected" = told they will
          not move forward. "none" = not about an application the reader submitted: job alerts, "jobs you may like",
          saved-job reminders, newsletters, marketing, salary figures, offers from job boards, or anything else.

        - A job board suggesting a job to apply for ("could be a match", "submit a quick application if you have any
          interest", "apply now") means the reader has NOT applied yet: stage "none". An interview or assessment
          invitation from a company is different: use "interview" or "assessment".

        - A conditional sentence such as "if you are not selected, ..." or "we will contact you if shortlisted" is NOT a
          rejection and NOT an interview; such emails are usually "applied".

        - company: the hiring company's name as written. Not the job board or hiring system (not LinkedIn, Workday,
          Greenhouse, Workable, SuccessFactors). Empty if not stated.

        - role: the job title exactly as written, without job ids or reference numbers. Empty if not stated.

        - postingLink: links appear as [link N]. The number of the link that opens this job's posting (often the one
          right after the job title), or 0 if there is none. Never a link to other or "similar" jobs.

        - confidence: 0 to 1, how sure you are about stage and company together.
        Use only what the email says.
        """;

    // Ollama's "format" field: the model's reply is forced into exactly this shape, so there's no free text to pick apart.
    // Field order matters: the model writes them top to bottom and can't go back, so the evidence (quote) comes before
    // the verdict (stage). A yes/no "is this an application?" field used to come first and got decided before the
    // model had read anything, then contradicted the stage it wrote right after; stage "none" now says that alone.
    private static readonly object Schema = new
    {
        type = "object",
        properties = new Dictionary<string, object>
        {
            ["quote"] = new { type = "string" },

            // No "offer" for now: job-board mail full of salary figures got mistaken for offers.
            // '@' is called a verbatim identifier, where putting one lets you use a C# reserved keyword (class, for, event?) as a variable/param name.
            ["stage"] = new { type = "string", @enum = new[] { "applied", "assessment", "interview", "rejected", "none" } },
            ["company"] = new { type = "string" },
            ["role"] = new { type = "string" },

            ["postingLink"] = new { type = "integer" },

            // High confidence on unrelated things should not be considered at all (which since we're not building our own model is kinda futile to list out anyway tbh)
            ["confidence"] = new { type = "number" },
        },
        required = new[] { "quote", "stage", "company", "role", "postingLink", "confidence" },
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ApplicationRead?> ReadAsync(MailItem mail, CancellationToken ct)
    {
        var (text, links) = NumberLinks(mail.BodyText);
        if (text.Length > settings.MaxBodyChars)

            // Same with Python slice syntax, returns the substring starting from 0 up to and excluding the index.
            text = text[..settings.MaxBodyChars];

        Answer answer;
        try
        {
            answer = await AskAsync($"From: {mail.FromName} <{mail.From}>\nSubject: {mail.Subject}\n\n{text}", ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            // This is called execption wrapping, e.g. how the underyling reason was the ones in the (), but the higher level exception thrown is an UnavailableException.This is so that the caller can handle
            // the failure consistently whilst, 'ex' is the InnerException which we can use for debugging.
            throw new OllamaUnavailableException($"Ollama at {settings.Url} (model {settings.Model}) didn't answer: {ex.Message}", ex);
        }

        var said = $"{mail.ReceivedAt:dd MMM} | {mail.From} | {mail.Subject} | stage={answer.Stage} " +
                   $"company={answer.Company} confidence={answer.Confidence:0.00} | quote: \"{answer.Quote}\"";
        if (string.Equals(answer.Stage, "none", StringComparison.OrdinalIgnoreCase))
        {
            log?.Invoke($"DROPPED {said}");
            return null;
        }
        var stage = answer.Stage?.ToLowerInvariant() switch
        {
            "applied" => ApplicationStage.Applied,
            "assessment" => ApplicationStage.Assessment,
            "interview" => ApplicationStage.Interview,
            "rejected" => ApplicationStage.Rejected,

            // '_' is called a discard pattern, when it matches anything that hasn't been matched previously
            // (...?) cast the value to a nullable type, as enum by default aren't allowed to hold nulls, and the )null afterwards represents no value.
            _ => (ApplicationStage?)null,
        };
        var company = Blank(answer.Company);

        // This evaluates the first failure condition rather then collecting every reason, the first applicable result is the basis for this entry to be considered unprocesseable. 
        var reason = stage is null ? "The model found no stage"
                   : company is null ? "The model found no company name"
                   : answer.Confidence < settings.MinConfidence ? $"Model unsure ({answer.Confidence:0.00}): \"{answer.Quote}\""
                   : null;
        log?.Invoke(reason is null ? $"KEPT    {said}" : $"REVIEW  {said} | why: {reason}");

        // C# lists are zero-indexed but the link[n] text past to AI isn't, i.e. subtract 1 for retrieval
        var posting = answer.PostingLink >= 1 && answer.PostingLink <= links.Count ? links[answer.PostingLink - 1] : null;
        return new ApplicationRead(stage, company, Blank(answer.Role), posting, reason);
    }

    /// <summary>
    /// Swaps every link for a short "[link N]" tag. Tracking links run to hundreds of characters, which a CPU model pays for in time, and the model only needs to say which one is the posting.
    /// </summary>
        public static (string Text, List<string> Links) NumberLinks(string body)
    {
        var links = new List<string>();
        var text = Urls().Replace(body, m =>
        {
            // This stores the original URL link matched using the regex group, whilst returning the index for the newly added link the links list. A caller can then retrieve the (text (link[n], actual URl list)
            // or deconstructs them 
            links.Add(m.Groups["u"].Value);
            return $"[link {links.Count}]";
        });
        return (text, links);
    }

    private async Task<Answer> AskAsync(string email, CancellationToken ct)
    {
        var request = new
        {
            model = settings.Model,
            stream = false,
            format = Schema,
            keep_alive = "10m", // keeps the model loaded between emails instead of reloading it each time
            options = new { temperature = 0 },
            messages = new[]
            {
                // {} this syntax creates an anonymous object, with named property, not new arrays in a strict sense. The new[] syntax tells C# to create an array and automatically infer its element type from 
                // the elements inside.
                new { role = "system", content = Prompt },
                new { role = "user", content = email },
            },
        };
        using var response = await http.PostAsJsonAsync(new Uri(new Uri(settings.Url), "/api/chat"), request, Json, ct);
        response.EnsureSuccessStatusCode();

        // This read deseialize the HTTP response consisting of JSON text into a C# object, so that we can access the properties of said response using C# syntax, e.g. chat.Message.Content
        var chat = await response.Content.ReadFromJsonAsync<ChatResponse>(Json, ct)
            ?? throw new InvalidOperationException("Empty reply from Ollama.");

        // And because the object is still of JSON fields, this deserialize the string into the Answer record, which maps the JSON properties to the var declared in the record, as the JsonSerializerDefaults
        // denotes a standardized format that makes property matching case-sensitive and converts pascal case into camel.
        return JsonSerializer.Deserialize<Answer>(chat.Message.Content, Json)
            ?? throw new InvalidOperationException("Ollama's reply wasn't the expected JSON.");
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private sealed record ChatResponse(ChatMessage Message);
    private sealed record ChatMessage(string Content);
    private sealed record Answer(string? Stage, string? Company, string? Role, int PostingLink, double Confidence, string? Quote);

    // A bare link, or one HtmlText kept next to its words as "[https://...]".
    [GeneratedRegex(@"\[?(?<u>https?://[^\s\]]+)\]?")]
    private static partial Regex Urls();
}
