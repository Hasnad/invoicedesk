using InvoiceDesk.Data;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InvoiceDesk.Tests;

public class ExtractionTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
    private sealed class Delays : ExtractionRetryPolicy
    {
        public override TimeSpan Delay(int attempt) => TimeSpan.FromSeconds(attempt switch { 1 => 5, 2 => 30, _ => 120 });
    }
    private sealed class Extractor(Func<CancellationToken, Task<ExtractionResult>> run) : IInvoiceExtractor
    {
        public Task<ExtractionResult> ExtractAsync(ExtractionInput input, CancellationToken ct = default) => run(ct);
    }
    private static ExtractionQueue Queue(Store s, Clock clock, IInvoiceExtractor? extractor = null) => new(s, extractor ?? s.Extractor, clock, new Delays(), s.Paths);
    private static async Task<Guid> Enqueue(Store s, Clock clock)
    {
        var service = new InvoiceService(s, s.Paths, clock, new(), s.Access);
        await using var stream = File.OpenRead(Path.Combine(s.Paths.Samples, "northstar.pdf"));
        return (await service.UploadAsync(stream, "northstar.pdf", "application/pdf")).Id;
    }

    [Fact]
    public async Task UpgradePreservesReviewedInvoicesWithoutEnqueuingThemAgain()
    {
        await using var s = new Store();
        Guid id;
        await using (var db = s.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261203204341_InitialLocalDemo");
            id = Guid.NewGuid(); var revisionId = Guid.NewGuid(); var lineId = Guid.NewGuid();
            // Populate the old schema directly: the current EF model includes newer columns.
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Invoices (Id,FileHash,StoredKey,OriginalName,ReceivedUtc,ExtractionState,ExtractionKind,PageCount,CurrentRevision,Version) VALUES ({id},'existing-reviewed-document','','',{DateTime.UtcNow},'NeedsReview','Demo extraction',1,1,'legacy-version')");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Revisions (Id,InvoiceId,Number,State,SupplierName,SupplierEmail,InvoiceNumber,InvoiceDate,Currency,Subtotal,Tax,Discount,Total) VALUES ({revisionId},{id},1,'Draft','Fictional Works','billing@works.example','FW-01','2026-10-01','USD',101,0,0,101)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Lines (Id,RevisionId,Position,Description,Quantity,UnitPrice,LineTotal) VALUES ({lineId},{revisionId},0,'Consulting',10000,10050,101)");
            await db.Database.MigrateAsync();
        }
        var d = (await s.Service.GetAsync(id))!;
        Assert.Equal("Fictional Works", d.Revision.SupplierName); Assert.Null(d.Job);
        await s.Service.SaveAsync(id, Draft.From(d.Revision), d.Invoice.Version, true);
        Assert.NotNull(await s.Service.ExportAsync(id, 1));
        Assert.False(await s.Queue.RunOneAsync());
    }

    [Fact]
    public async Task IntakeAtomicallyQueuesWithoutCallingExtractorAndBlocksReview()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        var d = (await s.Service.GetAsync(id))!;
        Assert.Equal("Queued", d.Invoice.ExtractionState); Assert.Equal("Queued", d.Job!.State);
        Assert.Empty(d.Revision.SupplierName); Assert.Empty(d.Attempts);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(id, RulesTests.Valid(), d.Invoice.Version, false));
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(id, RulesTests.Valid(), d.Invoice.Version, true));
        var duplicate = await Enqueue(s, clock); Assert.Equal(id, duplicate);
        await using var db = s.CreateDbContext(); Assert.Single(await db.Jobs.ToListAsync());
        Assert.True(await Queue(s, clock).RunOneAsync());
        d = (await s.Service.GetAsync(id))!; Assert.Equal("NeedsReview", d.Invoice.ExtractionState); Assert.Equal("Northstar Studio", d.Revision.SupplierName);
        Assert.Equal("FixtureMatched", Assert.Single(d.Attempts).ResultCode);
    }

    [Fact]
    public async Task JobInsertFailureRollsBackInvoiceRevisionActivityAndFile()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock();
        await using (var db = s.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_job BEFORE INSERT ON Jobs BEGIN SELECT RAISE(ABORT, 'test failure'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => Enqueue(s, clock));
        await using var check = s.CreateDbContext();
        Assert.Empty(await check.Invoices.ToListAsync()); Assert.Empty(await check.Revisions.ToListAsync());
        Assert.Empty(await check.Activity.ToListAsync()); Assert.Empty(await check.Jobs.ToListAsync());
        Assert.Empty(Directory.GetFiles(s.Paths.Documents));
    }

    [Fact]
    public async Task QueuedCancellationPreventsClaimAndStaleCancellationCannotStopNewWork()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock); var q = Queue(s, clock);
        var queued = (await s.Service.GetAsync(id))!;
        var claim = (await q.ClaimAsync())!;
        await Assert.ThrowsAsync<InvoiceException>(() => new ExtractionControls(s, clock, s.Access).ChangeAsync(id, queued.Invoice.Version, false));
        var processing = (await s.Service.GetAsync(id))!;
        await q.FailAsync(claim, ExtractionError.Timeout, true);
        var pending = (await s.Service.GetAsync(id))!; Assert.Equal("Queued", pending.Job!.State);
        await new ExtractionControls(s, clock, s.Access).ChangeAsync(id, pending.Invoice.Version, false);
        clock.Advance(TimeSpan.FromDays(1)); Assert.Null(await q.ClaimAsync());
        Assert.False(await q.CompleteAsync(claim, new(true, RulesTests.Valid())));
        Assert.Equal("NeedsReview", (await s.Service.GetAsync(id))!.Invoice.ExtractionState);
    }

    [Fact]
    public async Task ProviderCancellationWithoutHostShutdownSchedulesTimeoutRetry()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        await Queue(s, clock, new Extractor(_ => throw new OperationCanceledException())).RunOneAsync();
        var d = (await s.Service.GetAsync(id))!;
        Assert.Equal("Timeout", d.Job!.ErrorCode); Assert.Equal("Queued", d.Job.State);
        Assert.Equal("Timeout", Assert.Single(d.Attempts).ResultCode);
    }

    [Fact]
    public async Task CompetingClaimsHaveExactlyOneWinner()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); await Enqueue(s, clock);
        var claims = await Task.WhenAll(Task.Run(() => Queue(s, clock).ClaimAsync()), Task.Run(() => Queue(s, clock).ClaimAsync()));
        Assert.Single(claims, c => c is not null);
        await using var db = s.CreateDbContext(); Assert.Single(await db.Attempts.ToListAsync());
    }

    [Fact]
    public async Task RestartReclaimsExpiredLeaseAndFencesOldCompletion()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        var oldWorker = Queue(s, clock); var first = (await oldWorker.ClaimAsync())!;
        Assert.Null(await Queue(s, clock).ClaimAsync());
        clock.Advance(ExtractionQueue.LeaseDuration);
        Assert.False(await oldWorker.CompleteAsync(first, new(true, RulesTests.Valid())));
        // A new worker/context has only the persisted SQLite job to recover from.
        var restarted = Queue(s, clock); var second = (await restarted.ClaimAsync())!;
        Assert.NotEqual(first.LeaseToken, second.LeaseToken); Assert.Equal(2, second.Attempts);
        Assert.False(await oldWorker.CompleteAsync(first, new(true, RulesTests.Valid())));
        Assert.True(await restarted.CompleteAsync(second, new(true, RulesTests.Valid())));
        var d = (await s.Service.GetAsync(id))!;
        Assert.Equal("Fictional Works", d.Revision.SupplierName); Assert.Contains(d.Attempts, a => a.ResultCode == "LeaseExpired");
        Assert.Equal("Completed", d.Job!.State);
    }

    [Fact]
    public async Task CancellationFencesLateWorkerAndPreservesManualReviewAndExports()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock); var q = Queue(s, clock);
        var claim = (await q.ClaimAsync())!; var processing = (await s.Service.GetAsync(id))!;
        await new ExtractionControls(s, clock, s.Access).ChangeAsync(id, processing.Invoice.Version, false);
        var manual = (await s.Service.GetAsync(id))!;
        Assert.Equal("Cancelled", manual.Job!.State); Assert.Equal("Cancelled", Assert.Single(manual.Attempts).ResultCode);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(id, RulesTests.Valid(), processing.Invoice.Version, false));
        await s.Service.SaveAsync(id, RulesTests.Valid(), manual.Invoice.Version, true);
        var csv = await s.Service.ExportAsync(id, 1);
        Assert.False(await q.CompleteAsync(claim, new(true, new Draft { SupplierName = "Late writer" })));
        Assert.Equal(csv, await s.Service.ExportAsync(id, 1));
        Assert.Equal("Fictional Works", (await s.Service.GetAsync(id))!.Revision.SupplierName);
    }

    [Fact]
    public async Task TransientFailuresRespectDueTimesAndStopAfterFourThenAllowExplicitRetry()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        var broken = new Extractor(_ => throw new ExtractionFailure(ExtractionError.Unavailable, true)); var q = Queue(s, clock, broken);
        foreach (var delay in new[] { 5, 30, 120 })
        {
            Assert.True(await q.RunOneAsync()); var queued = (await s.Service.GetAsync(id))!;
            Assert.Equal("Queued", queued.Job!.State); Assert.Equal(clock.GetUtcNow().UtcDateTime.AddSeconds(delay), queued.Job.NextAttemptUtc);
            Assert.False(await q.RunOneAsync()); clock.Advance(TimeSpan.FromSeconds(delay));
        }
        Assert.True(await q.RunOneAsync()); var failed = (await s.Service.GetAsync(id))!;
        Assert.Equal("Failed", failed.Job!.State); Assert.Equal(4, failed.Attempts.Count); Assert.False(await q.RunOneAsync());
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(id, RulesTests.Valid(), failed.Invoice.Version, false));
        await new ExtractionControls(s, clock, s.Access).ChangeAsync(id, failed.Invoice.Version, true);
        Assert.True(await Queue(s, clock).RunOneAsync());
        var done = (await s.Service.GetAsync(id))!; Assert.Equal("Completed", done.Job!.State); Assert.Equal(1, done.Job.Attempts); Assert.Equal(5, done.Attempts.Count);
        await Assert.ThrowsAsync<InvoiceException>(() => new ExtractionControls(s, clock, s.Access).ChangeAsync(id, done.Invoice.Version, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermanentOrInvalidOutputFailsOnceWithoutLeakingDiagnostics(bool invalidOutput)
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        var broken = new Extractor(_ => invalidOutput
            ? Task.FromResult(new ExtractionResult(true, new Draft { Total = -1 }))
            : throw new ExtractionFailure(ExtractionError.UnsupportedDocument, false));
        var q = Queue(s, clock, broken); Assert.True(await q.RunOneAsync()); clock.Advance(TimeSpan.FromDays(1));
        Assert.False(await q.RunOneAsync()); var d = (await s.Service.GetAsync(id))!;
        Assert.Equal("Failed", d.Job!.State); Assert.Single(d.Attempts);
        await new ExtractionControls(s, clock, s.Access).ChangeAsync(id, d.Invoice.Version, false);
        d = (await s.Service.GetAsync(id))!; await s.Service.SaveAsync(id, RulesTests.Valid(), d.Invoice.Version, false);
        d = (await s.Service.GetAsync(id))!; await Assert.ThrowsAsync<InvoiceException>(() => new ExtractionControls(s, clock, s.Access).ChangeAsync(id, d.Invoice.Version, true));
    }

    [Fact]
    public async Task UnexpectedExceptionIsSanitizedAndBounded()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        await Queue(s, clock, new Extractor(_ => throw new Exception("secret invoice body credential"))).RunOneAsync();
        var d = (await s.Service.GetAsync(id))!; Assert.Equal("InternalError", Assert.Single(d.Attempts).ResultCode);
        Assert.DoesNotContain(d.Activity, a => a.Result.Contains("secret")); Assert.Equal("InternalError", d.Job!.ErrorCode);
    }

    [Fact]
    public async Task RepeatedCrashesExhaustBudgetAndDoNotCreateFifthAttempt()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock);
        for (var i = 0; i < 4; i++) { Assert.NotNull(await Queue(s, clock).ClaimAsync()); clock.Advance(ExtractionQueue.LeaseDuration); }
        Assert.Null(await Queue(s, clock).ClaimAsync()); var d = (await s.Service.GetAsync(id))!;
        Assert.Equal("Failed", d.Job!.State); Assert.Equal(4, d.Attempts.Count); Assert.All(d.Attempts, a => Assert.Equal("LeaseExpired", a.ResultCode));
    }

    [Fact]
    public async Task HostCancellationLeavesRecoverableWorkWithoutSuccess()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock); using var stop = new CancellationTokenSource();
        var q = Queue(s, clock, new Extractor(ct => { stop.Cancel(); ct.ThrowIfCancellationRequested(); throw new InvalidOperationException(); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => q.RunOneAsync(ct: stop.Token));
        var d = (await s.Service.GetAsync(id))!; Assert.Equal("Processing", d.Job!.State); Assert.Null(Assert.Single(d.Attempts).EndedUtc);
        Assert.Empty(d.Revision.SupplierName); clock.Advance(ExtractionQueue.LeaseDuration);
        Assert.True(await Queue(s, clock).RunOneAsync()); Assert.Equal("Completed", (await s.Service.GetAsync(id))!.Job!.State);
    }

    [Fact]
    public async Task UnexpectedDraftVersionChangeRejectsCompletion()
    {
        await using var s = new Store(); await s.Init(); var clock = new Clock(); var id = await Enqueue(s, clock); var q = Queue(s, clock);
        var claim = (await q.ClaimAsync())!;
        await using (var db = s.CreateDbContext())
        {
            var invoice = await db.Invoices.SingleAsync(); invoice.Version = Guid.NewGuid().ToString("N");
            invoice.ExtractionState = "NeedsReview"; var revision = await db.Revisions.SingleAsync(); revision.SupplierName = "Human change";
            await db.SaveChangesAsync();
        }
        Assert.False(await q.CompleteAsync(claim, new(true, RulesTests.Valid())));
        clock.Advance(ExtractionQueue.LeaseDuration); Assert.Null(await q.ClaimAsync());
        Assert.Equal("Human change", (await s.Service.GetAsync(id))!.Revision.SupplierName);
    }
}
