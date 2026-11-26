using MailDashboard.Core.Documents;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Sync;
using MailDashboard.Web.Data;
using MailDashboard.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace MailDashboard.Web.Tests;

/// <summary>Runs the real SQLite mapping on a throwaway database file, so mapping mistakes show up here and not in the browser.</summary>
public sealed class DocumentServiceTests : IDisposable
{
    private readonly string dbPath = Path.Combine(Path.GetTempPath(), $"maildash-test-{Guid.NewGuid():N}.db");
    private readonly DocumentService service;
    private readonly RecordingNotifier notifier = new();
    private static readonly AppUser Alice = new("alice-oid", "Alice");
    private static readonly AppUser Bob = new("bob-oid", "Bob");

    public DocumentServiceTests()
    {
        var factory = new Factory(new DbContextOptionsBuilder<MailDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False").Options);
        using (var db = factory.CreateDbContext())
            db.Database.EnsureCreated();
        service = new DocumentService(factory, notifier);
    }

    [Fact]
    public async Task Sync_saves_documents_and_pdfs_and_skips_them_next_time()
    {
        var first = await SyncRunner.RunAsync(Samples(), service, Alice.Owner, DateTimeOffset.MinValue, default);
        var second = await SyncRunner.RunAsync(Samples(), service, Alice.Owner, DateTimeOffset.MinValue, default);

        Assert.Equal(10, first.NewDocuments);
        Assert.Equal(0, second.NewDocuments);

        var docs = await service.ListAsync(Alice.Owner);
        Assert.Equal(10, docs.Count);
        Assert.True(docs.SequenceEqual(docs.OrderByDescending(d => d.Source.ReceivedAtUtc)), "newest first");

        var acme = docs.Single(d => d.Extracted.DocNumber == "INV-2231");
        Assert.Equal(4520m, acme.Extracted.Amount);
        var pdf = await service.GetAttachmentAsync(acme.Id, Alice.Owner);
        Assert.NotNull(pdf);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Bytes, 0, 4));

        var bodyOnly = docs.Single(d => d.Extracted.DocNumber == "KS-118");
        Assert.Null(bodyOnly.AttachmentId);
    }

    [Fact]
    public async Task Users_only_see_and_touch_their_own_documents()
    {
        await SyncRunner.RunAsync(Samples(), service, Alice.Owner, DateTimeOffset.MinValue, default);
        var aliceDoc = (await service.ListAsync(Alice.Owner)).First(d => d.AttachmentId is not null);

        Assert.Empty(await service.ListAsync(Bob.Owner));
        Assert.Null(await service.GetAttachmentAsync(aliceDoc.Id, Bob.Owner));
        Assert.False(await service.DecideAsync(aliceDoc.Id, Bob, DecisionAction.Approve, null));
    }

    [Fact]
    public async Task Decisions_are_saved_with_history_and_notify()
    {
        await SyncRunner.RunAsync(Samples(), service, Alice.Owner, DateTimeOffset.MinValue, default);
        var id = (await service.ListAsync(Alice.Owner)).First().Id;

        Assert.True(await service.DecideAsync(id, Alice, DecisionAction.Approve, "ok"));
        Assert.False(await service.DecideAsync(id, Alice, DecisionAction.Approve, "again"));
        Assert.True(await service.DecideAsync(id, Alice, DecisionAction.Reopen, "wrong amount"));
        Assert.True(await service.DecideAsync(id, Alice, DecisionAction.Reject, "duplicate"));

        var doc = (await service.ListAsync(Alice.Owner)).Single(d => d.Id == id);
        Assert.Equal(DocStatus.Rejected, doc.Decision.Status);
        Assert.Equal("Alice", doc.Decision.By);
        Assert.Equal("duplicate", doc.Decision.Comment);
        Assert.Equal(["Approve", "Reopen", "Reject"], doc.History.Select(h => h.Action));
        Assert.Equal(3, notifier.Count);
    }

    public void Dispose()
    {
        foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
            if (File.Exists(f))
                File.Delete(f);
    }

    private static FolderMailSource Samples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MailDashboard.slnx")))
                return new FolderMailSource(Path.Combine(dir.FullName, "samples"));
        throw new InvalidOperationException("Repo root not found.");
    }

    private sealed class Factory(DbContextOptions<MailDbContext> options) : IDbContextFactory<MailDbContext>
    {
        public MailDbContext CreateDbContext() => new(options);
    }

    private sealed class RecordingNotifier : INotifier
    {
        public int Count { get; private set; }
        public Task NotifyAsync(TrackedDocument doc, AuditEntry entry, CancellationToken ct) { Count++; return Task.CompletedTask; }
    }
}
