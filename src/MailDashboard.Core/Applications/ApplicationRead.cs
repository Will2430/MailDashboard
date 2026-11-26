namespace MailDashboard.Core.Applications;

/// <summary>The steps an application moves through. Rejected can follow any of the others.</summary>
public enum ApplicationStage { Applied, Assessment, Interview, Offer, Rejected }

/// <summary>
/// What one email says about one job application, as a reader saw it. ReviewReason is set when the reader isn't
/// sure (no stage, no company, low confidence), so the email lands in the "Needs review" tab instead of being dropped.
/// </summary>
public sealed record ApplicationRead(
    ApplicationStage? Stage,
    string? Company,
    string? Role,
    string? PostingUrl,
    string? ReviewReason)
{
    public bool NeedsReview => ReviewReason is not null;
}
