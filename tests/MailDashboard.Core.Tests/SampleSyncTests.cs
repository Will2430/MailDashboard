using MailDashboard.Core.Documents;
using MailDashboard.Core.Mail;
using MailDashboard.Core.Recognition;
using MailDashboard.Core.Sync;

namespace MailDashboard.Core.Tests;

/// <summary>Runs the real pipeline over samples/*.eml (made by tools/MailDashboard.SampleGen).</summary>
public class SampleSyncTests
{
    private const string Owner = "local-demo";

    [Fact]
    public async Task Every_sample_is_recognised_as_expected()
    {
        var store = new ListStore();
        var result = await SyncRunner.RunAsync(new FolderMailSource(SamplesFolder()), store, Owner, DateTimeOffset.MinValue, default);

        Assert.Equal(10, result.EmailsRead);
        Assert.Equal(10, result.NewDocuments); // 10 emails: newsletter skipped, one email holds two PDFs

        var byName = store.Docs.ToDictionary(d => d.Source.MessageId.Split('@')[0] + "|" + d.Source.AttachmentName, d => d.Extracted);
        void Expect(string key, DocType type, string? docNo, decimal? amount, string? currency, bool needsOcr = false)
        {
            var e = byName[key];
            Assert.True(type == e.Type, $"{key}: type {e.Type}");
            Assert.True(docNo == e.DocNumber, $"{key}: doc no {e.DocNumber}");
            Assert.True(amount == e.Amount, $"{key}: amount {e.Amount}");
            Assert.True(currency == e.Currency, $"{key}: currency {e.Currency}");
            Assert.True(needsOcr == e.NeedsOcr, $"{key}: needsOcr {e.NeedsOcr}");
        }

        Expect("01-acme-invoice|Acme_INV-2231.pdf", DocType.Invoice, "INV-2231", 4520m, "MYR");
        Expect("02-bright-statement|statement_nov.pdf", DocType.Invoice, "BL-0977", 812.50m, "USD");
        Expect("03-kopi-body-invoice|", DocType.Invoice, "KS-118", 236.40m, "MYR");
        Expect("04-northwind-po|PO-55012.pdf", DocType.PurchaseOrder, "PO-55012", 15300m, "SGD");
        Expect("05-fwd-order|order_7781.pdf", DocType.PurchaseOrder, "7781", 9870m, "MYR");
        Expect("06-delta-quotation|Q-2026-114.pdf", DocType.Quotation, "Q-2026-114", 3450m, "USD");
        Expect("07-evergreen-quote|QT_5521.pdf", DocType.Quotation, "QT-5521", 1280m, "MYR");
        Expect("09-fajar-scan|scan_0012.pdf", DocType.Invoice, null, null, null, needsOcr: true);
        Expect("10-orion-two-pdfs|INV-4410.pdf", DocType.Invoice, "INV-4410", 2000m, "MYR");
        Expect("10-orion-two-pdfs|PO-4410.pdf", DocType.PurchaseOrder, "PO-4410", 2000m, "MYR");
        Assert.DoesNotContain(store.Docs, d => d.Source.MessageId.StartsWith("08-newsletter"));
        Assert.Equal("PO-88123", byName["01-acme-invoice|Acme_INV-2231.pdf"].RefPoNumber);
    }

    [Fact]
    public async Task Syncing_twice_adds_nothing_new()
    {
        var store = new ListStore();
        var source = new FolderMailSource(SamplesFolder());
        await SyncRunner.RunAsync(source, store, Owner, DateTimeOffset.MinValue, default);
        var second = await SyncRunner.RunAsync(source, store, Owner, DateTimeOffset.MinValue, default);

        Assert.Equal(0, second.NewDocuments);
        Assert.Equal(10, second.AlreadySeen);
        Assert.Equal(10, store.Docs.Count);
    }

    [Fact]
    public async Task Another_owner_gets_their_own_copy()
    {
        var store = new ListStore();
        var source = new FolderMailSource(SamplesFolder());
        await SyncRunner.RunAsync(source, store, "alice", DateTimeOffset.MinValue, default);
        var bob = await SyncRunner.RunAsync(source, store, "bob", DateTimeOffset.MinValue, default);
        Assert.Equal(10, bob.NewDocuments);
    }

    private static string SamplesFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MailDashboard.slnx")))
                return Path.Combine(dir.FullName, "samples");
        throw new InvalidOperationException("Repo root not found.");
    }

    private sealed class ListStore : IDocumentStore
    {
        public List<TrackedDocument> Docs { get; } = [];

        public Task<HashSet<DocKey>> GetKeysAsync(string owner, CancellationToken ct) =>
            Task.FromResult(Docs.Where(d => d.Source.Owner == owner).Select(d => d.Source.Key).ToHashSet());

        public Task AddAsync(IReadOnlyList<IngestedDocument> documents, CancellationToken ct)
        {
            Docs.AddRange(documents.Select(d => d.Document));
            return Task.CompletedTask;
        }
    }
}
