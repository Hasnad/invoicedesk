using InvoiceDesk.Data;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Extraction;

public enum ExtractionError { Unavailable, InvalidOutput, UnsupportedDocument, Timeout, InternalError, MissingCredentials, Refused, ProviderRejected }
public sealed class ExtractionFailure(ExtractionError code, bool transient) : Exception("Extraction could not complete.")
{
    public ExtractionError Code { get; } = code;
    public bool Transient { get; } = transient;
}

public class ExtractionRetryPolicy
{
    public virtual TimeSpan Delay(int attempt) => TimeSpan.FromSeconds((attempt switch { 1 => 5, 2 => 30, _ => 120 }) * (0.9 + Random.Shared.NextDouble() * 0.2));
}

// Each operation owns its context. SQLite write transactions serialize claims; the conditional
// UPDATE and fresh token also fence a contender which observed an earlier candidate.
public class ExtractionQueue(IDbContextFactory<InvoiceDb> factory, IInvoiceExtractor extractor, TimeProvider clock, ExtractionRetryPolicy retry, DataPaths paths)
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    public const int MaxAttempts = 4;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static string Token() => Guid.NewGuid().ToString("N");
    private void Event(InvoiceDb db, Invoice invoice, string action, string result, string actor = "Extraction worker") => db.Activity.Add(new ActivityEvent
    { InvoiceId = invoice.Id, Revision = invoice.CurrentRevision, Actor = actor, Action = action, Result = result, OccurredUtc = Now });

    public async Task<ExtractionJob?> ClaimAsync(Guid? invoiceId = null, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = Now;
        var query = db.Jobs.Where(j => (j.State == "Queued" && j.NextAttemptUtc <= now) || (j.State == "Processing" && j.LeaseExpiresUtc <= now));
        if (invoiceId is not null) query = query.Where(j => j.InvoiceId == invoiceId);
        var job = await query.OrderBy(j => j.NextAttemptUtc).ThenBy(j => j.Id).FirstOrDefaultAsync(ct);
        if (job is null) return null;
        var lease = Token();
        var claimed = await db.Jobs.Where(j => j.Id == job.Id && j.LeaseToken == job.LeaseToken &&
            ((j.State == "Queued" && j.NextAttemptUtc <= now) || (j.State == "Processing" && j.LeaseExpiresUtc <= now)))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.LeaseToken, lease), ct);
        if (claimed != 1) return null;
        job.LeaseToken = lease;
        var invoice = await db.Invoices.SingleAsync(i => i.Id == job.InvoiceId, ct);
        var abandoned = await db.Attempts.Where(a => a.JobId == job.Id && a.EndedUtc == null).ToListAsync(ct);
        foreach (var a in abandoned) { a.EndedUtc = now; a.ResultCode = "LeaseExpired"; }
        if (invoice.Version != job.ExpectedVersion || invoice.CurrentRevision != (await db.Revisions.SingleAsync(r => r.Id == job.RevisionId, ct)).Number)
        {
            job.State = "Cancelled"; job.LeaseExpiresUtc = null; job.ErrorCode = "DraftChanged";
            Event(db, invoice, "Extraction discarded", "Draft version changed; candidate cannot overwrite reviewed data.");
            // Preserve the invoice version and human state.
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return null;
        }
        invoice.Version = Token(); job.ExpectedVersion = invoice.Version;
        if (job.Attempts >= MaxAttempts)
        {
            job.State = invoice.ExtractionState = "Failed"; job.LeaseExpiresUtc = null; job.ErrorCode = "LeaseExpired";
            Event(db, invoice, "Extraction failed", "Automatic attempt limit reached after interrupted work.");
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return null;
        }
        job.State = invoice.ExtractionState = "Processing"; job.Attempts++;
        job.LeaseExpiresUtc = now + LeaseDuration; job.ErrorCode = "";
        db.Attempts.Add(new ExtractionAttempt { JobId = job.Id, LeaseToken = lease, ProviderKind = job.ProviderKind, StartedUtc = now });
        Event(db, invoice, "Extraction started", $"Attempt {job.Attempts} of {MaxAttempts}; expiring lease acquired.");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return job;
    }

    public async Task<bool> CompleteAsync(ExtractionJob claim, ExtractionResult result, CancellationToken ct = default)
    {
        if (result.Recognized) Money.RequireStorable(result.Candidate);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await Owned(db, claim, ct); if (job is null) return false;
        var invoice = await db.Invoices.SingleAsync(i => i.Id == job.InvoiceId, ct);
        var revision = await db.Revisions.Include(r => r.Lines).SingleAsync(r => r.Id == job.RevisionId, ct);
        if (invoice.Version != job.ExpectedVersion || revision.State != "Draft" || invoice.CurrentRevision != revision.Number) return false;
        db.Lines.RemoveRange(revision.Lines);
        // An unknown document must remain empty even if an extractor supplies accidental fields.
        (result.Recognized ? result.Candidate : new Draft()).Apply(revision);
        db.Lines.AddRange(revision.Lines);
        invoice.ExtractionState = "NeedsReview"; invoice.Version = Token(); job.ExpectedVersion = invoice.Version;
        invoice.ExtractionKind = job.ProviderKind == "OpenAI" ? "Live extraction · OpenAI · human review required" : result.Recognized ? "Demo extraction · sample document" : "Manual entry · demo provider cannot extract this document";
        job.State = "Completed"; job.LeaseExpiresUtc = null;
        await EndAttempt(db, job, job.ProviderKind == "OpenAI" ? "CandidateReceived" : result.Recognized ? "FixtureMatched" : "ManualEntryRequired", ct);
        Event(db, invoice, job.ProviderKind == "OpenAI" ? "Live candidate received" : result.Recognized ? "Demo extraction" : "Manual entry required", job.ProviderKind == "OpenAI" ? "Structured provider fields received. Human review and financial validation required; no confidence or approval inferred." : result.Recognized
            ? "Candidate fields loaded from an exact fixture hash. Human review required."
            : "Unknown hash. No fields extracted; enter the invoice manually.");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
    }

    private Task<ExtractionJob?> Owned(InvoiceDb db, ExtractionJob claim, CancellationToken ct)
    {
        var now = Now;
        return db.Jobs.SingleOrDefaultAsync(j => j.Id == claim.Id && j.State == "Processing" && j.LeaseToken == claim.LeaseToken && j.LeaseExpiresUtc > now, ct);
    }
    private async Task EndAttempt(InvoiceDb db, ExtractionJob job, string code, CancellationToken ct)
    {
        var attempt = await db.Attempts.SingleAsync(a => a.JobId == job.Id && a.LeaseToken == job.LeaseToken, ct);
        attempt.EndedUtc = Now; attempt.ResultCode = code;
    }

    public async Task FailAsync(ExtractionJob claim, ExtractionError code, bool transient, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await Owned(db, claim, ct); if (job is null) return;
        var invoice = await db.Invoices.SingleAsync(i => i.Id == job.InvoiceId, ct);
        if (invoice.Version != job.ExpectedVersion) return;
        job.ErrorCode = code.ToString(); job.LeaseExpiresUtc = null;
        job.State = invoice.ExtractionState = transient && job.Attempts < MaxAttempts ? "Queued" : "Failed";
        job.NextAttemptUtc = Now + retry.Delay(job.Attempts);
        invoice.Version = Token(); job.ExpectedVersion = invoice.Version;
        await EndAttempt(db, job, job.ErrorCode, ct);
        Event(db, invoice, job.State == "Queued" ? "Extraction retry scheduled" : "Extraction failed", $"{job.ErrorCode}. Attempt {job.Attempts} of {MaxAttempts}.");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }

    public async Task<bool> RunOneAsync(Guid? invoiceId = null, CancellationToken ct = default)
    {
        var claim = await ClaimAsync(invoiceId, ct); if (claim is null) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == claim.InvoiceId, ct);
            var input = new ExtractionInput(invoice.FileHash, Path.Combine(paths.Documents, invoice.StoredKey), invoice.ContentType, claim.ProviderKind, claim.Model);
            var result = await extractor.ExtractAsync(input, timeout.Token).WaitAsync(timeout.Token);
            await CompleteAsync(claim, result, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Keep the attempt durable; reclaim after expiry on restart, never report success.
            throw;
        }
        catch (OperationCanceledException) { await FailAsync(claim, ExtractionError.Timeout, true, ct); }
        catch (ExtractionFailure ex) { await FailAsync(claim, ex.Code, ex.Transient, ct); }
        catch (InvoiceException) { await FailAsync(claim, ExtractionError.InvalidOutput, false, ct); }
        catch (Exception) { await FailAsync(claim, ExtractionError.InternalError, true, ct); }
        return true;
    }

    public async Task ChangeAsync(Guid invoiceId, string expectedVersion, bool retryJob, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
        var job = await db.Jobs.SingleAsync(j => j.InvoiceId == invoiceId, ct);
        if (invoice.Version != expectedVersion) throw new InvoiceException("This invoice changed in another tab. Reload before changing extraction.");
        if (retryJob && (job.State != "Failed" || invoice.Version != job.ExpectedVersion))
            throw new InvoiceException("Only an unchanged failed extraction can be retried. Reviewed drafts cannot be overwritten.");
        if (!retryJob && job.State is not ("Queued" or "Processing" or "Failed")) throw new InvoiceException("Extraction has already ended.");
        var active = await db.Attempts.Where(a => a.JobId == job.Id && a.EndedUtc == null).ToListAsync(ct);
        foreach (var a in active) { a.EndedUtc = Now; a.ResultCode = "Cancelled"; }
        job.LeaseToken = Token(); job.LeaseExpiresUtc = null; job.ErrorCode = "";
        invoice.Version = Token(); job.ExpectedVersion = invoice.Version;
        if (retryJob)
        {
            job.State = invoice.ExtractionState = "Queued"; job.Attempts = 0; job.NextAttemptUtc = Now;
            invoice.ExtractionKind = job.ProviderKind == "OpenAI" ? "Live extraction queued · OpenAI" : "Demo extraction queued";
        }
        else
        {
            job.State = "Cancelled"; invoice.ExtractionState = "NeedsReview";
            invoice.ExtractionKind = "Manual entry · extraction cancelled by operator";
        }
        Event(db, invoice, retryJob ? "Extraction manually retried" : "Extraction cancelled", retryJob ? "New bounded attempt cycle requested by local operator." : "Lease invalidated. Manual entry enabled; late results will be discarded.", "Local operator");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}

public sealed class ExtractionWorker(ExtractionQueue queue, ILogger<ExtractionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { if (await queue.RunOneAsync(ct: stoppingToken)) continue; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Extraction queue operation failed; durable work will be retried."); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
