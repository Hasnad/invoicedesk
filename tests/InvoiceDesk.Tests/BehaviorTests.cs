using System.Text;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Exports;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;

namespace InvoiceDesk.Tests;

public class RulesTests
{
    internal static Draft Valid() => new()
    {
        SupplierName = "Fictional Works",
        SupplierEmail = "billing@works.example",
        InvoiceNumber = "FW-01",
        InvoiceDate = new DateOnly(2026, 10, 1),
        Currency = "USD",
        Subtotal = 1.01m, Tax = 0, Discount = 0,
        Total = 1.01m,
        Lines = [new() { Description = "Consulting", Quantity = 1m, UnitPrice = 1.005m, LineTotal = 1.01m }]
    };
    [Fact]
    public void RoundEachLineAwayFromZeroBeforeSumming()
    {
        var d = Valid();
        d.Lines.Add(new() { Description = "Second item", Quantity = 1, UnitPrice = 1.005m, LineTotal = 1.01m });
        d.Subtotal = d.Total = 2.02m;
        Assert.Empty(Money.Validate(d)); Assert.Equal(-1.01m, Money.Round(-1.005m));
        d.Subtotal = 2.01m; Assert.Contains(Money.Validate(d), x => x.Field == "Subtotal");
    }
    [Theory]
    [InlineData("0.001", 100)]
    [InlineData("1.00001", 10000)]
    public void RejectPrecisionRatherThanTruncate(string input, int scale) => Assert.Throws<InvoiceException>(() => Money.ToInteger(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture), scale));
    [Fact]
    public void RejectNegativeCreditNotesUnsupportedCurrencyAndDates()
    {
        var d = Valid(); d.Total = -1; d.Currency = "JPY"; d.DueDate = new DateOnly(2026, 9, 30);
        var issues = Money.Validate(d);
        Assert.Contains(issues, x => x.Field == "Total"); Assert.Contains(issues, x => x.Field == "Currency"); Assert.Contains(issues, x => x.Field == "DueDate");
        Assert.Throws<InvoiceException>(() => Money.RequireStorable(d));
    }
    [Fact]
    public void HugeValuesAreRejectedWithoutOverflowOrPartialCoercion()
    {
        var d = Valid(); d.Lines[0].Quantity = decimal.MaxValue; d.Total = decimal.MaxValue;
        Assert.NotEmpty(Money.Validate(d)); Assert.Throws<InvoiceException>(() => Money.RequireStorable(d));
    }
    [Theory]
    [InlineData("=SUM(A1:A2)")]
    [InlineData(" +cmd")]
    [InlineData("-42")]
    [InlineData("@SUM(1)")]
    [InlineData("\tcmd")]
    [InlineData(" \rcmd")]
    [InlineData("\n=1+1")]
    [InlineData("\u2003=cmd")]
    [InlineData("\u2003\tcmd")]
    [InlineData("\ufeff =cmd")]
    public void CsvNeutralizesFormulaLikeText(string text) => Assert.StartsWith("\"'", CsvWriter.Text(text));
    [Fact]
    public void CsvQuotesAndKeepsNumericColumnsNumeric()
    {
        var r = new InvoiceRevision(); var d = Valid(); d.SupplierName = "Fictional, \"Works\"\nLtd"; d.Apply(r);
        var csv = CsvWriter.Build(r);
        Assert.Contains("\"Fictional, \"\"Works\"\"\nLtd\"", csv);
        Assert.Contains(",1,1.005,1.01,1.01,0.00,0.00,1.01\r\n", csv);
    }
}

public sealed class TestAccess(Guid? workspaceId = null, bool isOwner = true) : IWorkspaceAccess
{
    public Task<WorkspaceUser> RequireAsync(bool owner = false, CancellationToken ct = default)
    {
        if (owner && !isOwner) throw new InvoiceException("Only a workspace owner can perform this action.");
        return Task.FromResult(new WorkspaceUser("test-user", workspaceId ?? Workspace.LegacyId, "Test operator", isOwner));
    }
}

public sealed class Store : IDbContextFactory<InvoiceDb>, IAsyncDisposable
{
    private readonly DbContextOptions<InvoiceDb> options;
    public DataPaths Paths { get; }
    public InvoiceService Service { get; }
    public IWorkspaceAccess Access { get; } = new TestAccess();
    public DemoExtractor Extractor { get; }
    public ExtractionQueue Queue { get; }
    public Store()
    {
        var root = Path.Combine(Path.GetTempPath(), "invoicedesk-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Paths = new(root, Path.Combine(AppContext.BaseDirectory, "samples"));
        options = new DbContextOptionsBuilder<InvoiceDb>().UseSqlite($"Data Source={Paths.Database};Pooling=False;Default Timeout=10").Options;
        Extractor = new DemoExtractor(Paths); Service = new(this, Paths, TimeProvider.System, new(), Access); Queue = new(this, Extractor, TimeProvider.System, new(), Paths);
    }
    public InvoiceDb CreateDbContext() => new(options);
    public async Task Init() { await using var db = CreateDbContext(); await db.Database.MigrateAsync(); }
    public async Task<UploadResult> Upload(string name = "northstar.pdf", string? displayName = null, string mime = "application/pdf")
    { await using var s = File.OpenRead(Path.Combine(Paths.Samples, name)); var result = await Service.UploadAsync(s, displayName ?? name, mime); await Queue.RunOneAsync(result.Id); return result; }
    public ValueTask DisposeAsync() { Directory.Delete(Paths.Root, recursive: true); return ValueTask.CompletedTask; }
}

public class PersistenceTests
{
    [Fact]
    public async Task FixtureFieldsAndManualEntryAreTruthful()
    {
        await using var s = new Store(); await s.Init();
        var known = await s.Upload(); var d = (await s.Service.GetAsync(known.Id))!;
        Assert.Equal("Northstar Studio", d.Revision.SupplierName); Assert.Equal(330m, d.Revision.Total); Assert.Equal(2, d.Revision.Lines.Count);
        var unknown = await s.Upload("unknown.pdf"); var u = (await s.Service.GetAsync(unknown.Id))!;
        Assert.StartsWith("Manual entry", u.Invoice.ExtractionKind); Assert.Empty(u.Revision.SupplierName); Assert.Empty(u.Revision.Currency); Assert.Empty(u.Revision.Lines); Assert.Null(u.Revision.Total);
    }
    [Fact]
    public async Task IdenticalUploadReturnsSameRecordAndCannotResetEdits()
    {
        await using var s = new Store(); await s.Init(); var first = await s.Upload(); var d = (await s.Service.GetAsync(first.Id))!;
        var input = Draft.From(d.Revision); input.SupplierName = "Corrected Studio";
        await s.Service.SaveAsync(first.Id, input, d.Invoice.Version, false);
        var second = await s.Upload(); Assert.True(second.Duplicate); Assert.Equal(first.Id, second.Id);
        Assert.Single(await s.Service.ListAsync()); Assert.Equal("Corrected Studio", (await s.Service.GetAsync(first.Id))!.Revision.SupplierName);
    }
    [Fact]
    public async Task CompetingUploadsAreIsolatedByUniqueHash()
    {
        await using var s = new Store(); await s.Init();
        var results = await Task.WhenAll(Task.Run(() => s.Upload()), Task.Run(() => s.Upload()));
        Assert.Equal(results[0].Id, results[1].Id); Assert.Single(await s.Service.ListAsync());
    }
    [Fact]
    public async Task StaleSaveRollsBackFieldsAndActivity()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload(); var original = (await s.Service.GetAsync(upload.Id))!;
        var first = Draft.From(original.Revision); first.SupplierName = "First writer";
        await s.Service.SaveAsync(upload.Id, first, original.Invoice.Version, false);
        var stale = Draft.From(original.Revision); stale.SupplierName = "Stale writer";
        var ex = await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, stale, original.Invoice.Version, false));
        Assert.Contains("another tab", ex.Message); var latest = (await s.Service.GetAsync(upload.Id))!;
        Assert.Equal("First writer", latest.Revision.SupplierName); Assert.Single(latest.Activity, x => x.Action == "Draft saved");
    }
    [Fact]
    public async Task SimultaneousSavesHaveOneWinner()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload(); var original = (await s.Service.GetAsync(upload.Id))!;
        async Task<bool> TrySave(string name)
        { var draft = Draft.From(original.Revision); draft.SupplierName = name; try { await s.Service.SaveAsync(upload.Id, draft, original.Invoice.Version, false); return true; } catch (InvoiceException) { return false; } }
        var results = await Task.WhenAll(Task.Run(() => TrySave("Writer A")), Task.Run(() => TrySave("Writer B")));
        Assert.Single(results, x => x);
    }
    [Fact]
    public async Task DiscrepancyApprovalIsAtomicAndCorrectionPersists()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload("cedar.pdf"); var d = (await s.Service.GetAsync(upload.Id))!;
        var input = Draft.From(d.Revision); Assert.Contains(Money.Validate(input), x => x.Field == "Total");
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, input, d.Invoice.Version, true));
        Assert.Equal("Draft", (await s.Service.GetAsync(upload.Id))!.Revision.State);
        input.Total = 60; await s.Service.SaveAsync(upload.Id, input, d.Invoice.Version, true);
        var fresh = (await s.Service.GetAsync(upload.Id))!; Assert.Equal(60, fresh.Revision.Total); Assert.Equal("Approved", fresh.Revision.State); Assert.Single(fresh.Exports);
    }
    [Fact]
    public async Task ApprovalRejectsMissingSupplierAndEmptyLines()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload("missing-supplier.pdf"); var d = (await s.Service.GetAsync(upload.Id))!;
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, Draft.From(d.Revision), d.Invoice.Version, true));
        var unknown = await s.Upload("unknown.pdf"); var u = (await s.Service.GetAsync(unknown.Id))!;
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(unknown.Id, Draft.From(u.Revision), u.Invoice.Version, true));
    }
    [Fact]
    public async Task ApprovedRevisionAndExportAreImmutableAcrossReopen()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!;
        await s.Service.SaveAsync(upload.Id, Draft.From(d.Revision), d.Invoice.Version, true);
        var approved = (await s.Service.GetAsync(upload.Id))!; var before = await s.Service.ExportAsync(upload.Id, 1);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, Draft.From(approved.Revision), approved.Invoice.Version, false));
        await s.Service.ReopenAsync(upload.Id, approved.Invoice.Version);
        var reopened = (await s.Service.GetAsync(upload.Id))!; var changed = Draft.From(reopened.Revision); changed.SupplierName = "New revision supplier";
        await s.Service.SaveAsync(upload.Id, changed, reopened.Invoice.Version, true);
        Assert.Equal(before, await s.Service.ExportAsync(upload.Id, 1)); Assert.Equal(before, await s.Service.ExportAsync(upload.Id, 1));
        Assert.NotEqual(before, await s.Service.ExportAsync(upload.Id, 2));
        var final = (await s.Service.GetAsync(upload.Id))!; Assert.Equal(2, final.Revisions.Count); Assert.Equal(2, final.Exports.Count);
        Assert.Equal("Northstar Studio", final.Revisions.Single(x => x.Number == 1).SupplierName);
    }
    [Fact]
    public async Task SqliteStoresScaledIntegersExactly()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!;
        var input = RulesTests.Valid(); await s.Service.SaveAsync(upload.Id, input, d.Invoice.Version, false);
        await using var db = s.CreateDbContext(); await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT typeof(Total), Total FROM Revisions";
        await using (var reader = await command.ExecuteReaderAsync()) { Assert.True(await reader.ReadAsync()); Assert.Equal("integer", reader.GetString(0)); Assert.Equal(101, reader.GetInt64(1)); }
        var fresh = (await s.Service.GetAsync(upload.Id))!; Assert.Equal(1.005m, fresh.Revision.Lines.Single().UnitPrice); Assert.Equal(1.01m, fresh.Revision.Total);
    }
    [Fact]
    public async Task SeedIsIdempotentAndMixedCurrenciesRemainSeparate()
    {
        await using var s = new Store(); await s.Init(); var seed = new DemoSeeder(s, s.Extractor, s.Paths, s.Queue, TimeProvider.System, new());
        await seed.SeedAsync(Workspace.LegacyId); var all = await s.Service.ListAsync(); Assert.Equal(4, all.Count);
        var north = all.Single(x => x.Revisions.Single().Currency == "USD"); var input = Draft.From(north.Revisions.Single()); input.SupplierName = "Edited seed";
        await s.Service.SaveAsync(north.Id, input, north.Version, false); var count = (await s.Service.ActivityAsync()).Count;
        await seed.SeedAsync(Workspace.LegacyId); Assert.Equal(count, (await s.Service.ActivityAsync()).Count); Assert.Equal("Edited seed", (await s.Service.GetAsync(north.Id))!.Revision.SupplierName);
        Assert.Equal(4, (await s.Service.ListAsync()).SelectMany(x => x.Revisions).GroupBy(x => x.Currency).Count());
    }
    [Fact]
    public async Task RejectSpoofedMalformedAndOversizedUploads()
    {
        await using var s = new Store(); await s.Init();
        await Assert.ThrowsAsync<InvoiceException>(() => s.Upload(mime: "image/png"));
        await Assert.ThrowsAsync<InvoiceException>(() => s.Upload(displayName: "bad.png"));
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream("not PDF"u8.ToArray()), "fake.pdf", "application/pdf"));
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream("%PDF-1.7 garbage without xref"u8.ToArray()), "bad.pdf", "application/pdf"));
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream(new byte[InvoiceService.UploadLimit + 1]), "big.pdf", "application/pdf"));
        Assert.Empty(await s.Service.ListAsync());
    }
    [Fact]
    public async Task UnsafeFilenameCannotEscapeDocumentDirectory()
    {
        await using var s = new Store(); await s.Init(); var upload = await s.Upload(displayName: "../../escape.pdf"); var d = (await s.Service.GetAsync(upload.Id))!;
        Assert.Equal("escape.pdf", d.Invoice.OriginalName); Assert.DoesNotContain("/", d.Invoice.StoredKey); Assert.True(File.Exists(Path.Combine(s.Paths.Documents, d.Invoice.StoredKey)));
    }
    [Fact]
    public async Task PdfPageLimitIsEnforced()
    {
        await using var s = new Store(); await s.Init(); var builder = new PdfDocumentBuilder();
        for (var i = 0; i < 11; i++) builder.AddPage(595, 842);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream(builder.Build()), "long.pdf", "application/pdf"));
    }
    [Fact]
    public async Task CancellationDoesNotCreateAnInvoice()
    {
        await using var s = new Store(); await s.Init(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.Service.UploadAsync(new MemoryStream(new byte[10]), "cancelled.pdf", "application/pdf", cts.Token));
        Assert.Empty(await s.Service.ListAsync());
    }
}
