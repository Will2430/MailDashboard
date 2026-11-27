using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Applications;

// One row per job application. Like TrackedDocument, the fields are grouped by who changes them and when:
//  - Job:      company + role, the "is this the same application?" key. Set by the first email; a later email may fill in a missing role.
//  - Progress: what the emails have said so far. Any matching email can move it, but the stage only moves forward (see ApplicationTracker).
//  - Notes:    yours. Sync only fills PostingUrl while it's empty, so a link you typed is never overwritten.
// Example: dtcpay's "thank you for applying" creates the row; their interview invite (role not named) moves Progress on that same row.
public sealed class JobApplication
{
    public int Id { get; set; }
    public string Owner { get; set; } = "";
    public JobIdentity Job { get; set; } = new();
    public JobProgress Progress { get; set; } = new();
    public JobNotes Notes { get; set; } = new();

    /// <summary>Every email that touched this application, oldest first.</summary>
    public List<ApplicationEvent> History { get; set; } = [];
}

public sealed class JobIdentity
{
    public string Company { get; set; } = "";
    public string? Role { get; set; }

    // Normalised copies used only for matching: "Capgemini Group" and "Capgemini" both become "capgemini".
    public string CompanyKey { get; set; } = "";
    public string? RoleKey { get; set; }
}

public sealed class JobProgress
{

    // An owned entity doesnt need its own PK because its identity is tied to the owner, but its still represented by a C# object.
    public ApplicationStage Stage { get; set; }
    public DateTime FirstEmailUtc { get; set; }
    public DateTime LastEmailUtc { get; set; }
}

public sealed class JobNotes
{
    public string? PostingUrl { get; set; }
    public string? Text { get; set; }
}

/// <summary>One email that touched an application. Stage is what that email said (null if it said no stage).</summary>
public sealed class ApplicationEvent
{
    public int Id { get; set; }
    public int JobApplicationId { get; set; }
    public ApplicationStage? Stage { get; set; }
    public MailRef Mail { get; set; } = new();
}

/// <summary>The few facts needed to show an email again and open the original. Shared by history entries and review items.</summary>
public sealed class MailRef
{
    public string MessageId { get; set; } = "";
    public string From { get; set; } = "";
    public string Subject { get; set; } = "";
    public DateTime ReceivedAtUtc { get; set; }
    public string? WebLink { get; set; }

    public static MailRef Of(MailItem m) => new()
    {
        MessageId = m.MessageId, From = m.From, Subject = m.Subject, ReceivedAtUtc = m.ReceivedAt.UtcDateTime, WebLink = m.WebLink,
    };
}

public enum ReviewStatus { Open, Done }

/// <summary>
/// An email the reader or tracker wasn't sure about, waiting in the "Needs review" tab. Kept after you deal with it (Status = Done)
/// so the next sync knows the email was already handled and doesn't ask again.
/// </summary>
public sealed class ReviewItem
{
    public int Id { get; set; }
    public string Owner { get; set; } = "";
    public MailRef Mail { get; set; } = new();

    /// <summary>What the reader made of it, plus why it went to review (ReviewReason).</summary>
    public ApplicationRead Guess { get; set; } = new(null, null, null, null, null);

    /// <summary>The existing application this email probably belongs to, if any.</summary>
    public int? SuggestedApplicationId { get; set; }
    public JobApplication? Suggested { get; set; }

    public ReviewStatus Status { get; set; }
}

/// <summary>An email that was already looked at, whatever the outcome (job alerts included), so it's never downloaded or read twice.</summary>
public sealed class SeenEmail
{
    public int Id { get; set; }
    public string Owner { get; set; } = "";
    public string MessageId { get; set; } = "";
}

/// <summary>Everything one person has: their applications and their review items. The tracker changes it; a store loads and saves it.</summary>
/* IEnumerable<T> is something that can provide a sequence of elements that you can iterate through, e.g. List, Strings, HashSet, all implement the interface which guarantees that you can enumerate their elements
  , i.e. the rationale here is it just have to be some collection which you can iterate through the strings. Its used merely because of the flexibility as well as based on the minimum required capaiblity of the function
  on that parameter? */
public sealed class ApplicationBook(List<JobApplication> applications, List<ReviewItem> reviews, IEnumerable<string>? seenIds = null)
{
    // [..] is a collection expression with a spread element, basically creating a separate collection based on the original 'enumerable' collection. 
    private readonly HashSet<string> seen = [.. seenIds ?? []];

    public List<JobApplication> Applications { get; } = applications;
    public List<ReviewItem> Reviews { get; } = reviews;

    /// <summary>Ids marked seen during this run, for the store to save.</summary>
    public List<string> NewlySeen { get; } = [];

    public void MarkSeen(string messageId)
    {
        if (seen.Add(messageId))
            NewlySeen.Add(messageId);
    }

    public bool HasSeen(string messageId) => seen.Contains(messageId)

        // This was because the previous version, the only place where the emails were stored is where it ended up, an application or for review, but after introducing batching, and preventing Gmail from reading
        // and downloading the read ones again, seen was introduced, and the latter two conditions now serves no purpose as Track() in ApplicationTracker always marks first.
        || Applications.Any(a => a.History.Any(e => e.Mail.MessageId == messageId)) || Reviews.Any(r => r.Mail.MessageId == messageId);
}
