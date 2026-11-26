using System.Net;
using System.Text.RegularExpressions;
using MailDashboard.Core.Mail;
using Microsoft.Graph;
using Microsoft.Graph.Models;

namespace MailDashboard.Web.Mail;

/// <summary>Reads the signed-in user's Outlook inbox through Microsoft Graph (needs the delegated Mail.Read permission).</summary>

/* - The client is responsible for communicating with Microsoft's Graph API, instead of HTTPS request, we can use SDKs, e.g. graph.Me.. is a high-level wrapper around the underlying HTTP request.
   - .Me is the current authenticated user.
   - GetAsync sends a GET request to Graph, and r is the request configuration object, the QueryParameters are properties corresponded to the OData (protocol used by APIs to support filtering, sorting and quering data)
   - ge means >=, .Top ask Graph to return atmost 50 emails in this request, but not relative to the entire operation, but rather each page can contain up to 50 emails */
public sealed partial class GraphMailSource(GraphServiceClient graph, int maxMessages) : IMailSource
{
    private static readonly string[] Fields = ["id", "internetMessageId", "subject", "from", "receivedDateTime", "hasAttachments", "body", "webLink"];

    public async Task<IReadOnlyList<MailItem>> FetchAsync(DateTimeOffset since, CancellationToken ct)
    {
        var items = new List<MailItem>();
        var inbox = graph.Me.MailFolders["inbox"].Messages;

        // This SDK builds an URL from this (OdataNextLink), in the case where there is a next page? with the same query parameters and a bookmark which starts after the 50th email. i.e. the subsequent pages
        // can use the URL with the filters applied on page 2.
        var page = await inbox.GetAsync(r =>
        {
            r.QueryParameters.Filter = $"receivedDateTime ge {since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
            r.QueryParameters.Orderby = ["receivedDateTime desc"];
            r.QueryParameters.Select = Fields;
            r.QueryParameters.Top = 50;
            AskForPlainTextBody(r.Headers);
        }, ct);

        // Graph returns 50 at a time plus a "next page" link.
        /* - .Value returns a list of email objects, and {} is a pattern matching syntax that checks for NON-NULL??, and 'messages' captures the entries that is non-null.
           - {} is called a property pattern where conditions are specified within the {}, and the object is check against that, however without conditions meant there is nothing to check for, i.e.it just checks
            whether its non-null or not. */
        while (page?.Value is { } messages)
        {
            foreach (var message in messages)
            {
                items.Add(await ToMailItemAsync(message, ct));
                if (items.Count >= maxMessages)
                    return items;
            }
            if (page.OdataNextLink is null)
                break;
            page = await inbox.WithUrl(page.OdataNextLink).GetAsync(r => AskForPlainTextBody(r.Headers), ct);
        }
        return items;
    }

    private async Task<MailItem> ToMailItemAsync(Message m, CancellationToken ct)
    {
        var attachments = new List<MailAttachment>();
        if (m.HasAttachments == true)
        {
            // This GET retrives the attachment separately using the messageId, and filters the collection to include objects that are FileAttachment instances.
            var list = await graph.Me.Messages[m.Id].Attachments.GetAsync(cancellationToken: ct);
            foreach (var file in list?.Value?.OfType<FileAttachment>() ?? [])
            {
                var a = new MailAttachment(file.Name ?? "attachment", file.ContentType ?? "", file.ContentBytes ?? []);
                if (a.IsPdf)
                    attachments.Add(a);
            }
        }

        var body = m.Body?.Content ?? "";
        if (m.Body?.ContentType == BodyType.Html)
            body = WebUtility.HtmlDecode(Tags().Replace(body, " "));

        return new MailItem(
            MessageId: m.InternetMessageId ?? m.Id ?? Guid.NewGuid().ToString(),
            From: m.From?.EmailAddress?.Address ?? "",
            FromName: m.From?.EmailAddress?.Name,
            Subject: m.Subject ?? "",
            ReceivedAt: m.ReceivedDateTime ?? DateTimeOffset.UtcNow,
            BodyText: body,
            WebLink: m.WebLink,
            Attachments: attachments);
    }

    // Kiora is the automatic boilerplate code generator that generates the API clients, e.g. the following is a type provided by Kiota to represent a HTTP header, and ask Outlook to return the email content as 
    // plain text rather then HTML, as a Grpah prefernce
    private static void AskForPlainTextBody(Microsoft.Kiota.Abstractions.RequestHeaders headers) =>
        headers.Add("Prefer", "outlook.body-content-type=\"text\"");

    /* - <
     * - [^>] : any character except >, ^ means NOT
     * - + means one or more of the item
     * - > 
     */
    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
}
