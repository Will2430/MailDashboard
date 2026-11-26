using System.Net;
using System.Runtime.CompilerServices;
using Google;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Requests;
using MailDashboard.Core.Mail;
using MailDashboard.Web.Services;
using MimeKit;

namespace MailDashboard.Web.Mail;

/// <summary>
/// Reads the signed-in user's Gmail (needs the gmail.readonly scope). Gmail can hand back each email as the raw
/// .eml text, so it goes through the same parser as Folder mode, headers included.
/// </summary>
// How it stays fast and under Gmail's per-minute quota, four parts working together:
//  - skipIds:      emails already looked at on an earlier sync (from ApplicationService). Without it every sync re-downloads all 200.
//  - MessageId:    set to Gmail's own id, because that's the one known *before* downloading; the email's Message-ID header isn't.
//  - BatchSize:    20 downloads go in one HTTP call (a Gmail "batch request"), and each batch is handed on as soon as it
//                  arrives, so the first rows show up after one round trip instead of after all 200.
//  - StoppedEarly: when Gmail says "rate limit", stop and keep what we have, so it gets saved and the next sync carries on
//                  from there instead of failing at the same point forever. The page shows it as a note.
// log: says how many emails the search matched, so "never downloaded" can be told apart from "the model said no".
public sealed class GmailMailSource(GmailService gmail, string query, int maxMessages, IReadOnlySet<string> skipIds, Action<string>? log = null) : IMailBatchSource
{
    // Same quota cost as one-by-one, far fewer round trips. Google advises staying well under its 100-per-batch cap.
    private const int BatchSize = 20;

    public string? StoppedEarly { get; private set; }

    public async Task<IReadOnlyList<MailItem>> FetchAsync(DateTimeOffset since, CancellationToken ct)
    {
        var all = new List<MailItem>();
        await foreach (var batch in FetchBatchesAsync(since, ct))
            all.AddRange(batch);
        return all;
    }

    public async IAsyncEnumerable<IReadOnlyList<MailItem>> FetchBatchesAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct)
    {
        var ids = await ListNewIdsAsync(since, ct);
        log?.Invoke($"Gmail search: {ids.Count} new emails to read since {since.ToLocalTime():dd MMM yyyy} " +
                    $"({skipIds.Count} handled before, max {maxMessages}). Query: {query}");
        var done = 0;
        foreach (var chunk in ids.Chunk(BatchSize))
        {
            var (items, rateLimited) = await DownloadAsync(chunk, ct);
            done += items.Count;
            if (items.Count > 0)
                yield return items;
            if (rateLimited)
            {
                StoppedEarly = $"Gmail's per-minute limit stopped this sync after {done} new emails. They're saved; wait a minute and press Sync now to continue.";
                yield break;
            }
        }
    }

    // Gmail search returns only ids (newest first), a page at a time. "after:" takes seconds since 1970.
    private async Task<List<string>> ListNewIdsAsync(DateTimeOffset since, CancellationToken ct)
    {
        var ids = new List<string>();
        string? pageToken = null;
        do
        {
            var list = gmail.Users.Messages.List("me");
            list.Q = $"{query} after:{since.ToUnixTimeSeconds()}";
            list.MaxResults = 100;
            list.PageToken = pageToken;
            ListMessagesResponse page;
            try
            {
                page = await list.ExecuteAsync(ct);
            }
            catch (GoogleApiException ex) when (IsMissingPermission(ex.HttpStatusCode, ex.Message))
            {
                throw new GmailPermissionMissingException(ex);
            }
            ids.AddRange((page.Messages ?? []).Select(m => m.Id).Where(id => !skipIds.Contains(id)));
            pageToken = page.NextPageToken;
        } while (pageToken is not null && ids.Count < maxMessages);
        return ids.Take(maxMessages).ToList();
    }

    // One HTTP call for the whole chunk; each email's answer (or error) comes back through its own callback.
    private async Task<(List<MailItem> Items, bool RateLimited)> DownloadAsync(string[] chunk, CancellationToken ct)
    {
        var raw = new (string Id, string? Raw)[chunk.Length];
        RequestError? firstError = null;
        var rateLimited = false;
        var batch = new BatchRequest(gmail);
        for (var i = 0; i < chunk.Length; i++)
        {
            var get = gmail.Users.Messages.Get("me", chunk[i]);
            get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Raw;
            var slot = i;
            raw[slot] = (chunk[slot], null);
            batch.Queue<Message>(get, (content, error, _, _) =>
            {
                if (error is not null)
                {
                    firstError ??= error;
                    rateLimited |= error.Code == 429 || (error.Errors?.Any(e => e.Reason is "rateLimitExceeded" or "userRateLimitExceeded") ?? false);
                }
                else
                    raw[slot] = (chunk[slot], content.Raw);
            });
        }
        await batch.ExecuteAsync(ct);

        if (firstError is not null && IsMissingPermission((HttpStatusCode)firstError.Code, firstError.Message))
            throw new GmailPermissionMissingException(new Exception(firstError.Message));

        var items = new List<MailItem>();
        foreach (var (id, rawText) in raw)
        {
            if (rawText is null)
                continue; // that one failed (usually the rate limit); it isn't marked seen, so a later sync retries it
            using var stream = new MemoryStream(FromBase64Url(rawText));
            var mime = await MimeMessage.LoadAsync(stream, ct);
            items.Add(FolderMailSource.ToMailItem(mime, fallbackId: id) with
            {
                MessageId = id,
                WebLink = $"https://mail.google.com/mail/u/0/#all/{id}",
            });
        }
        return (items, rateLimited);
    }

    // Pressing Continue with the Gmail box unticked still signs you in, but Gmail then answers 403 "insufficient scopes".
    private static bool IsMissingPermission(HttpStatusCode status, string? message) =>
        status == HttpStatusCode.Forbidden && (message?.Contains("insufficient", StringComparison.OrdinalIgnoreCase) ?? false);

    // Gmail uses the URL-safe base64 alphabet (- and _ instead of + and /) and drops the trailing '=' padding.
    private static byte[] FromBase64Url(string s)
    {
        var b64 = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
    }
}
