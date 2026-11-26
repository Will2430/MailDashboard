using MailDashboard.Core.Applications;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Sync;

namespace MailDashboard.Core.Tests;

/// <summary>The tracker and the sync pipeline, fed ready-made reads: no model needed, whatever reader is plugged in later.</summary>
public class ApplicationTrackerTests
{
    private const string Owner = "alice";
    private readonly ApplicationBook book = new([], []);
    private int nextId;

    private MailItem Mail(int day) =>
        new($"m{++nextId}", "talent@acme.com", null, "Subject", new DateTimeOffset(2026, 11, day, 9, 0, 0, TimeSpan.Zero), "", null, []);

    private static ApplicationRead Read(ApplicationStage? stage, string? company = "Acme", string? role = null, string? url = null, string? why = null) =>
        new(stage, company, role, url, why);

    private TrackOutcome Track(ApplicationRead? read, int day = 1) => ApplicationTracker.Track(book, Owner, Mail(day), read);

    [Fact]
    public void Later_email_without_a_role_updates_the_one_open_application()
    {
        Assert.Equal(TrackOutcome.Created, Track(Read(ApplicationStage.Applied, role: "Backend Engineer"), 1));
        Assert.Equal(TrackOutcome.Updated, Track(Read(ApplicationStage.Interview), 5));

        var app = Assert.Single(book.Applications);
        Assert.Equal(ApplicationStage.Interview, app.Progress.Stage);
        Assert.Equal(2, app.History.Count);
        Assert.Equal(new DateTime(2026, 11, 5, 9, 0, 0), app.Progress.LastEmailUtc);
    }

    [Fact]
    public void Stage_never_moves_backwards_when_emails_arrive_out_of_order()
    {
        Track(Read(ApplicationStage.Interview, role: "Backend Engineer"), 5);
        Track(Read(ApplicationStage.Applied, role: "Backend Engineer"), 1);

        var app = Assert.Single(book.Applications);
        Assert.Equal(ApplicationStage.Interview, app.Progress.Stage);
        Assert.Equal(new DateTime(2026, 11, 1, 9, 0, 0), app.Progress.FirstEmailUtc);
    }

    [Fact]
    public void Same_company_written_differently_is_still_the_same_application()
    {
        Track(Read(ApplicationStage.Applied, "Capgemini Group", "DevOps Engineer"));
        Assert.Equal(TrackOutcome.Updated, Track(Read(ApplicationStage.Rejected, "Capgemini", "DevOps Engineer"), 2));
        Assert.Equal(ApplicationStage.Rejected, Assert.Single(book.Applications).Progress.Stage);
    }

    [Fact]
    public void Different_role_at_the_same_company_is_a_separate_application()
    {
        Track(Read(ApplicationStage.Applied, role: "Backend Engineer"));
        Assert.Equal(TrackOutcome.Created, Track(Read(ApplicationStage.Applied, role: "Data Analyst"), 2));
        Assert.Equal(2, book.Applications.Count);
    }

    [Fact]
    public void Similar_role_goes_to_review_with_a_suggestion()
    {
        Track(Read(ApplicationStage.Applied, role: "Software Engineer"));
        Assert.Equal(TrackOutcome.ForReview, Track(Read(ApplicationStage.Applied, role: "Senior Software Engineer"), 2));

        var review = Assert.Single(book.Reviews);
        Assert.Same(book.Applications[0], review.Suggested);
        Assert.StartsWith("Similar role", review.Guess.ReviewReason);
    }

    [Fact]
    public void Rejection_without_a_role_goes_to_review_when_several_are_open()
    {
        Track(Read(ApplicationStage.Applied, role: "Backend Engineer"));
        Track(Read(ApplicationStage.Applied, role: "Data Analyst"), 2);
        Assert.Equal(TrackOutcome.ForReview, Track(Read(ApplicationStage.Rejected), 6));
        Assert.All(book.Applications, a => Assert.Equal(ApplicationStage.Applied, a.Progress.Stage));
    }

    [Fact]
    public void Reader_doubt_goes_to_review_and_not_an_application_is_ignored()
    {
        Assert.Equal(TrackOutcome.ForReview, Track(Read(ApplicationStage.Rejected, why: "Model unsure (0.40)")));
        Assert.Equal(TrackOutcome.Ignored, Track(null));
        Assert.Empty(book.Applications);
    }

    [Fact]
    public void Same_email_twice_is_only_counted_once()
    {
        var m = Mail(1);
        ApplicationTracker.Track(book, Owner, m, Read(ApplicationStage.Applied));
        Assert.Equal(TrackOutcome.AlreadySeen, ApplicationTracker.Track(book, Owner, m, Read(ApplicationStage.Applied)));
        Assert.Single(Assert.Single(book.Applications).History);
    }

    [Fact]
    public void A_posting_link_you_typed_is_never_overwritten()
    {
        Track(Read(ApplicationStage.Applied, role: "Backend Engineer"));
        book.Applications[0].Notes.PostingUrl = "https://acme.example/my-copy";
        Track(Read(ApplicationStage.Applied, role: "Backend Engineer", url: "https://www.linkedin.com/jobs/view/123/"), 2);
        Assert.Equal("https://acme.example/my-copy", book.Applications[0].Notes.PostingUrl);
    }

    [Fact]
    public void Resolving_a_review_adds_to_the_suggestion_or_tracks_new_and_only_once()
    {
        Track(Read(ApplicationStage.Applied, role: "Software Engineer"));
        Track(Read(ApplicationStage.Applied, role: "Senior Software Engineer"), 2);
        var review = book.Reviews[0];

        Assert.True(ApplicationTracker.Resolve(book, review, ReviewChoice.AddToSuggested));
        Assert.Equal(2, book.Applications[0].History.Count);
        Assert.Equal(ReviewStatus.Done, review.Status);
        Assert.False(ApplicationTracker.Resolve(book, review, ReviewChoice.TrackAsNew));

        Track(Read(null, "Globex", why: "The model found no stage"), 3);
        Assert.True(ApplicationTracker.Resolve(book, book.Reviews[1], ReviewChoice.TrackAsNew));
        Assert.Equal("Globex", book.Applications[1].Job.Company);
    }

    [Theory]
    [InlineData("Capgemini Group", "capgemini")]
    [InlineData("Stronium Sdn. Bhd.", "stronium")]
    [InlineData("Acme Pte Ltd", "acme")]
    [InlineData("Group", "group")]
    public void Company_key_ignores_legal_suffixes(string company, string key) =>
        Assert.Equal(key, ApplicationKeys.Company(company));

    // ---- the sync pipeline ----

    [Fact]
    public async Task Batched_source_is_saved_in_chunks_with_progress_after_each()
    {
        var store = new MemoryStore();
        var reports = new List<SyncResult>();
        var batches = Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, 12).Select(_ => Mail(1)).ToList()).ToList();
        var reader = new FakeReader(m => Read(ApplicationStage.Applied, $"Co {m.MessageId}"));

        var result = await new ApplicationProfile(store, reader, reports.Add).RunAsync(new BatchSource(batches), Owner, DateTimeOffset.MinValue, default);

        Assert.Equal(new SyncResult(36, 36, 0), result);
        Assert.Equal(36, store.Book.Applications.Count);
        // Each batch of 12 saves twice (after 10, then the leftover 2), so the board updates 6 times, counts only growing.
        Assert.Equal([10, 12, 22, 24, 34, 36], reports.Select(r => r.NewDocuments));
    }

    [Fact]
    public async Task Second_sync_skips_handled_emails_without_asking_the_reader()
    {
        var store = new MemoryStore();
        var mails = Enumerable.Range(0, 5).Select(_ => Mail(1)).ToList();
        var reader = new FakeReader(m => m.MessageId == mails[0].MessageId ? null : Read(ApplicationStage.Applied, $"Co {m.MessageId}"));
        var profile = new ApplicationProfile(store, reader);

        await profile.RunAsync(new BatchSource([mails]), Owner, DateTimeOffset.MinValue, default);
        var second = await profile.RunAsync(new BatchSource([mails]), Owner, DateTimeOffset.MinValue, default);

        Assert.Equal(new SyncResult(5, 0, 5), second); // the ignored one is remembered too
        Assert.Equal(5, reader.Calls);
    }

    [Fact]
    public async Task When_the_reader_fails_midway_what_was_read_is_kept_and_the_rest_stays_unread()
    {
        var store = new MemoryStore();
        var mails = Enumerable.Range(0, 5).Select(_ => Mail(1)).ToList();
        var reader = new FakeReader(m => m.MessageId == mails[3].MessageId
            ? throw new OllamaUnavailableException("down", new HttpRequestException())
            : Read(ApplicationStage.Applied, $"Co {m.MessageId}"));

        await Assert.ThrowsAsync<OllamaUnavailableException>(() =>
            new ApplicationProfile(store, reader).RunAsync(new BatchSource([mails]), Owner, DateTimeOffset.MinValue, default));

        Assert.Equal(3, store.Book.Applications.Count);
        Assert.False(store.Book.HasSeen(mails[3].MessageId));
        Assert.False(store.Book.HasSeen(mails[4].MessageId));
    }

    [Fact]
    public async Task When_stopped_midway_what_was_read_is_kept_and_the_rest_stays_unread()
    {
        var store = new MemoryStore();
        var mails = Enumerable.Range(0, 5).Select(_ => Mail(1)).ToList();
        using var stop = new CancellationTokenSource();
        // Stands in for the Stop button being pressed while the 4th email is with the model.
        var reader = new FakeReader(m =>
        {
            if (m.MessageId != mails[3].MessageId)
                return Read(ApplicationStage.Applied, $"Co {m.MessageId}");
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ApplicationProfile(store, reader).RunAsync(new BatchSource([mails]), Owner, DateTimeOffset.MinValue, stop.Token));

        Assert.Equal(3, store.Book.Applications.Count);
        Assert.False(store.Book.HasSeen(mails[3].MessageId));
        Assert.False(store.Book.HasSeen(mails[4].MessageId));
    }

    private sealed class FakeReader(Func<MailItem, ApplicationRead?> read) : IApplicationReader
    {
        public int Calls { get; private set; }

        public Task<ApplicationRead?> ReadAsync(MailItem mail, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(read(mail));
        }
    }

    private sealed class BatchSource(List<List<MailItem>> batches) : IMailBatchSource
    {
        public Task<IReadOnlyList<MailItem>> FetchAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<MailItem>>(batches.SelectMany(b => b).ToList());

        public async IAsyncEnumerable<IReadOnlyList<MailItem>> FetchBatchesAsync(DateTimeOffset since, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var b in batches)
            {
                await Task.Yield();
                yield return b;
            }
        }
    }

    private sealed class MemoryStore : IApplicationStore
    {
        public ApplicationBook Book { get; } = new([], []);

        public Task UpdateAsync(string owner, Action<ApplicationBook> change, CancellationToken ct)
        {
            change(Book);
            return Task.CompletedTask;
        }

        // The book lives for the whole test, so NewlySeen holds every email it has ever marked.
        public Task<HashSet<string>> GetSeenIdsAsync(string owner, CancellationToken ct) => Task.FromResult(Book.NewlySeen.ToHashSet());
    }
}
