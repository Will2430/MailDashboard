using MailDashboard.Core.Applications;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Sync;
using MailDashboard.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace MailDashboard.Web.Tests;

/// <summary>Runs the application tables on a throwaway SQLite file, so mapping mistakes show up here and not in the browser.</summary>
public sealed class ApplicationServiceTests : IDisposable
{
    private readonly string dbPath = Path.Combine(Path.GetTempPath(), $"maildash-apps-test-{Guid.NewGuid():N}.db");
    private readonly ApplicationService service;

    // Five emails and what a reader would say about each: an application and its interview, a rejection with a posting
    // link, a job alert (null = not an application), and one the reader wasn't sure about.
    private static readonly (MailItem Mail, ApplicationRead? Read)[] Inbox =
    [
        (Mail("m1", 1), new(ApplicationStage.Applied, "dtcpay", "Java Backend Developer", null, null)),
        (Mail("m2", 5), new(ApplicationStage.Interview, "dtcpay", null, null, null)),
        (Mail("m3", 3), new(ApplicationStage.Rejected, "Capgemini Group", "DevOps Engineer", "https://jobs.example/7", null)),
        (Mail("m4", 2), null),
        (Mail("m5", 4), new(null, "Acme Robotics", null, null, "The model found no stage")),
    ];

    public ApplicationServiceTests()
    {
        var factory = new Factory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False").Options);
        using (var db = factory.CreateDbContext())
            db.Database.EnsureCreated();
        service = new ApplicationService(factory);
    }

    private Task<SyncResult> SyncAsync(string owner, IEnumerable<(MailItem Mail, ApplicationRead? Read)> inbox)
    {
        var list = inbox.ToList();
        var reads = list.ToDictionary(x => x.Mail.MessageId, x => x.Read);
        return new ApplicationProfile(service, new TableReader(reads)).RunAsync(new ListSource(list.Select(x => x.Mail).ToList()), owner, DateTimeOffset.MinValue, default);
    }

    [Fact]
    public async Task Sync_builds_rows_survives_a_reload_and_adds_nothing_the_second_time()
    {
        var first = await SyncAsync("alice", Inbox);
        var second = await SyncAsync("alice", Inbox);
        Assert.Equal(4, first.NewDocuments); // 2 rows created, 1 updated, 1 for review; the alert changes nothing
        Assert.Equal(0, second.NewDocuments);
        Assert.Equal(5, second.AlreadySeen);
        Assert.Equal(5, (await service.GetSeenIdsAsync("alice")).Count); // what the Gmail source will skip
        Assert.Empty(await service.GetSeenIdsAsync("bob"));

        var board = await service.ListAsync("alice");
        Assert.Equal(2, board.Applications.Count);
        Assert.True(board.Applications.SequenceEqual(board.Applications.OrderByDescending(a => a.Progress.LastEmailUtc)), "newest email first");

        var dtcpay = board.Applications.Single(a => a.Job.CompanyKey == "dtcpay");
        Assert.Equal(ApplicationStage.Interview, dtcpay.Progress.Stage);
        Assert.Equal([ApplicationStage.Applied, ApplicationStage.Interview], dtcpay.History.Select(e => e.Stage));
        Assert.NotNull(dtcpay.Notes); // all-empty group must still load as an object

        var capgemini = board.Applications.Single(a => a.Job.CompanyKey == "capgemini");
        Assert.Equal("https://jobs.example/7", capgemini.Notes.PostingUrl);

        var review = Assert.Single(board.OpenReviews);
        Assert.Equal("Acme Robotics", review.Guess.Company);
        Assert.Null(review.Guess.Stage);
        Assert.True(review.Guess.NeedsReview);
    }

    [Fact]
    public async Task Notes_and_review_answers_are_saved_and_owner_checked()
    {
        await SyncAsync("alice", Inbox);
        var board = await service.ListAsync("alice");
        var app = board.Applications[0];
        var review = board.OpenReviews[0];

        Assert.False(await service.SaveNotesAsync(app.Id, "bob", "https://x.example", "not mine"));
        Assert.True(await service.SaveNotesAsync(app.Id, "alice", " https://jobs.example/1 ", "Payments backend, Java + Kafka"));
        Assert.False(await service.ResolveAsync(review.Id, "bob", ReviewChoice.Dismiss));
        Assert.True(await service.ResolveAsync(review.Id, "alice", ReviewChoice.TrackAsNew));
        Assert.False(await service.ResolveAsync(review.Id, "alice", ReviewChoice.Dismiss));

        board = await service.ListAsync("alice");
        Assert.Equal("https://jobs.example/1", board.Applications.Single(a => a.Id == app.Id).Notes.PostingUrl);
        Assert.Equal(3, board.Applications.Count);
        Assert.Empty(board.OpenReviews);
        Assert.Empty((await service.ListAsync("bob")).Applications);
    }

    [Fact]
    public async Task A_review_can_point_at_a_row_created_in_the_same_sync()
    {
        await SyncAsync("alice",
        [
            (Mail("g1", 1), new(ApplicationStage.Applied, "Globex", "Software Engineer", null, null)),
            (Mail("g2", 2), new(ApplicationStage.Applied, "Globex", "Senior Software Engineer", null, null)),
        ]);

        var board = await service.ListAsync("alice");
        var review = Assert.Single(board.OpenReviews);
        Assert.NotNull(review.Suggested);
        Assert.Equal("Software Engineer", review.Suggested.Job.Role);

        Assert.True(await service.ResolveAsync(review.Id, "alice", ReviewChoice.AddToSuggested));
        Assert.Equal(2, (await service.ListAsync("alice")).Applications.Single().History.Count);
    }

    public void Dispose()
    {
        foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
            if (File.Exists(f))
                File.Delete(f);
    }

    private static MailItem Mail(string id, int day) =>
        new(id, "talent@example.com", null, "Subject", new DateTimeOffset(2026, 11, day, 9, 0, 0, TimeSpan.Zero), "", null, []);

    /// <summary>Stands in for the model: answers from a fixed table.</summary>
    private sealed class TableReader(Dictionary<string, ApplicationRead?> reads) : IApplicationReader
    {
        public Task<ApplicationRead?> ReadAsync(MailItem mail, CancellationToken ct) => Task.FromResult(reads[mail.MessageId]);
    }

    private sealed class ListSource(IReadOnlyList<MailItem> mails) : IMailSource
    {
        public Task<IReadOnlyList<MailItem>> FetchAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult(mails);
    }

    private sealed class Factory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}
