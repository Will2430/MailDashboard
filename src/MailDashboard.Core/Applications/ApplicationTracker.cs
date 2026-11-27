using MailDashboard.Core.Mail;

namespace MailDashboard.Core.Applications;

public enum TrackOutcome { Ignored, AlreadySeen, Created, Updated, ForReview }

public enum ReviewChoice { AddToSuggested, TrackAsNew, Dismiss }

/// <summary>Decides what one email does to a person's applications: new row, update an existing row, or ask for review.</summary>
public static class ApplicationTracker
{
    /// <summary>Applies an already-made read (from any IApplicationReader). Reading is done first because a model call is slow and async.</summary>
    public static TrackOutcome Track(ApplicationBook book, string owner, MailItem mail, ApplicationRead? read)
    {
        if (book.HasSeen(mail.MessageId))
            return TrackOutcome.AlreadySeen;
        book.MarkSeen(mail.MessageId);
        if (read is null)
            return TrackOutcome.Ignored;

        var email = MailRef.Of(mail);
        if (read.NeedsReview)
        {
            // Last paramter is supposed to be the suggested job application that is related, i.e. it checks if the Company for the current app is null, else .. -> refers to Match() fucntion's comment
            AddReview(book, owner, email, read, read.Company is null ? null : Match(book, read).App);
            return TrackOutcome.ForReview;
        }

        var (app, doubt) = Match(book, read);
        if (doubt is not null)
        {
            // 'with' allows you to create a copy with specific property changed, e.g. here it takes the read object, creates a copy of it and change that copy's Review Reason to whatever doubt is.
            AddReview(book, owner, email, read with { ReviewReason = doubt }, app);
            return TrackOutcome.ForReview;
        }
        if (app is null)
        {
            // Applications here is a list of JobApplication, i.e. Add is just .append
            book.Applications.Add(Create(owner, email, read));
            return TrackOutcome.Created;
        }
        Apply(app, email, read);
        return TrackOutcome.Updated;
    }

    /// <summary>Your answer to a review item. Returns false if it's already done or the choice isn't possible for it.</summary>
    public static bool Resolve(ApplicationBook book, ReviewItem item, ReviewChoice choice)
    {
        if (item.Status != ReviewStatus.Open)
            return false;
        switch (choice)
        {
            case ReviewChoice.AddToSuggested when item.Suggested is { } app:
                Apply(app, item.Mail, item.Guess);
                break;
            case ReviewChoice.TrackAsNew when item.Guess.Company is not null:
                book.Applications.Add(Create(item.Owner, item.Mail, item.Guess));
                break;
            case ReviewChoice.Dismiss:
                break;
            default:
                return false;
        }
        item.Status = ReviewStatus.Done;
        return true;
    }

    /// <summary>
    /// Finds the application this read belongs to. App null + Doubt null = it's a new application.
    /// Doubt set = a likely match exists but the tracker isn't sure, so a person decides.
    /// </summary>
   
    // Else check whether the company name retrieved from the LLM (Packaged in the AR record) matches any one of the Applicaton's Job Identity's company key, put the App entry in a list.
    private static (JobApplication? App, string? Doubt) Match(ApplicationBook book, ApplicationRead read)
    {
        
        // Read's Company field is declared as a string? nullable, so when it goes into a string parameter, the compiler would warn, the '!' just tells it this isnt a null here, thereby silencing the warning.
        var companyKey = ApplicationKeys.Company(read.Company!);
        var sameCompany = book.Applications.Where(a => a.Job.CompanyKey == companyKey).ToList();

        if (read.Role is { } role)
        {

            var roleKey = ApplicationKeys.Role(role);

            // checks for similar role from the App entry of the same company, if that also matches return that corresponding App entry in a tuple with 'no' Doubt.
            if (sameCompany.FirstOrDefault(a => a.Job.RoleKey == roleKey) is { } exact)
                return (exact, null);

            // entries with no roles but same company into a list and return that entry in a tuple instead.
            var roleless = sameCompany.Where(a => a.Job.RoleKey is null).ToList();
            if (roleless.Count == 1)
                return (roleless[0], null);

            // the k is the rolekey string, and if said string matches the rolekey from LLM retrieval OR v.v. then the role is considered similar, the var 'similar' is assigned the App entry and returned. 
            // **Extra Attention on the (k))), where the outermost ) denotes the outcome of the expression.**
            if (sameCompany.FirstOrDefault(a => a.Job.RoleKey is { } k && (k.Contains(roleKey) || roleKey.Contains(k))) is { } similar)
                return (similar, $"Similar role already tracked: {similar.Job.Role}");
            return (null, null); // a different role at the same company is its own application
        }

        // No role named (common in rejections): only safe when exactly one application there is still open.
        /* If a role is not found for the read retrieved, check for open application of the same company, and if its 1, then this mail belongs to that entry, else if its greater then 1, then mark is for review,
           else if there is no entry matches the newly retrieved app entry, i.e. create a new one, elif its > 0 and open count == 0, means all application had been rejected, and thereby returns the latest app
           entry still and suggestions for review. (in the case another mail came through with no role from the same company, in the case we reapplied, a rejection mail or some other shenanigans etc.) */
        var open = sameCompany.Where(a => a.Progress.Stage != ApplicationStage.Rejected).ToList();
        if (open.Count == 1)
            return (open[0], null);
        if (open.Count > 1)

            // returns the latest app entry.
            return (Latest(open), "Role not named, and several open applications at this company");
        return sameCompany.Count == 0 ? (null, null) : (Latest(sameCompany), "Role not named, and every application at this company is already closed");
    }

    private static JobApplication Create(string owner, MailRef email, ApplicationRead read)
    {
        var app = new JobApplication
        {
            Owner = owner,
            Job = new JobIdentity
            {
                Company = read.Company!,
                CompanyKey = ApplicationKeys.Company(read.Company!),
                Role = read.Role,
                RoleKey = read.Role is null ? null : ApplicationKeys.Role(read.Role),
            },
            Progress = new JobProgress { Stage = read.Stage ?? ApplicationStage.Applied, FirstEmailUtc = email.ReceivedAtUtc, LastEmailUtc = email.ReceivedAtUtc },
        };
        Apply(app, email, read);
        return app;
    }

    private static void Apply(JobApplication app, MailRef email, ApplicationRead read)
    {
        app.History.Add(new ApplicationEvent { Stage = read.Stage, Mail = email });

        // Enum order is the journey order (Applied -> ... -> Rejected), so "bigger" = further along. This keeps
        // the stage right even when emails arrive out of order, e.g. an old "received" email synced after the interview invite.
        if (read.Stage is { } stage && stage > app.Progress.Stage)
            app.Progress.Stage = stage;
        if (email.ReceivedAtUtc < app.Progress.FirstEmailUtc)
            app.Progress.FirstEmailUtc = email.ReceivedAtUtc;
        if (email.ReceivedAtUtc > app.Progress.LastEmailUtc)
            app.Progress.LastEmailUtc = email.ReceivedAtUtc;

        if (app.Job.Role is null && read.Role is not null)
            (app.Job.Role, app.Job.RoleKey) = (read.Role, ApplicationKeys.Role(read.Role));

        // null-coalescing assignment operator, assigns the value on the right only if the left is currently null.
        app.Notes.PostingUrl ??= read.PostingUrl;
    }

    private static void AddReview(ApplicationBook book, string owner, MailRef email, ApplicationRead read, JobApplication? suggested) =>
        book.Reviews.Add(new ReviewItem { Owner = owner, Mail = email, Guess = read, Suggested = suggested, Status = ReviewStatus.Open });

    // MaxBy() returns the entire object based on the max value of a specified property, unlike Max() which only returns the value itself.
    private static JobApplication Latest(List<JobApplication> apps) => apps.MaxBy(a => a.Progress.LastEmailUtc)!;
}
