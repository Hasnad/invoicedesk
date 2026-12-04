using System.Security.Cryptography;
using InvoiceDesk.Features.PublicDemo;
using System.Text.Json;
using InvoiceDesk.Features.Purchasing;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Exports;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using InvoiceDesk.Features.Extraction;

namespace InvoiceDesk.Features.Invoices;

public record UploadResult(Guid Id, bool Duplicate);
public record InvoiceDetail(Invoice Invoice, InvoiceRevision Revision, List<ActivityEvent> Activity, List<InvoiceRevision> Revisions, List<CsvSnapshot> Exports, ExtractionJob? Job, List<ExtractionAttempt> Attempts);

public class InvoiceService(IDbContextFactory<InvoiceDb> factory, DataPaths paths, TimeProvider clock, ExtractionOptions options, IWorkspaceAccess access, DemoOptions? demo = null)
{
    private readonly DemoOptions profile = demo ?? new();
    public const int UploadLimit = 10 * 1024 * 1024;
    private static void Event(InvoiceDb db, Invoice i, WorkspaceUser user, string action, string result) =>
        db.Activity.Add(new ActivityEvent { InvoiceId = i.Id, Revision = i.CurrentRevision, Actor = user.Name, Action = action, Result = result });

    public async Task<List<Invoice>> ListAsync(CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Invoices.AsNoTracking().Where(i => i.WorkspaceId == user.WorkspaceId).Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery()
            .OrderByDescending(x => x.ReceivedUtc).ToListAsync(ct);
    }

    public async Task<List<ActivityEvent>> ActivityAsync(CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Activity.AsNoTracking().Where(a => db.Invoices.Any(i => i.Id == a.InvoiceId && i.WorkspaceId == user.WorkspaceId)).OrderByDescending(x => x.Id).Take(200).ToListAsync(ct);
    }

    public async Task<InvoiceDetail?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        // Read invoice, job and attempts from one SQLite snapshot while the worker commits.
        await db.Database.OpenConnectionAsync(ct);
        using var snapshot = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await db.Database.UseTransactionAsync(snapshot, ct);
        var invoice = await db.Invoices.AsNoTracking().Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery().SingleOrDefaultAsync(x => x.Id == id && x.WorkspaceId == user.WorkspaceId, ct);
        if (invoice is null) return null;
        var activities = await db.Activity.AsNoTracking().Where(x => x.InvoiceId == id).OrderByDescending(x => x.Id).Take(100).ToListAsync(ct);
        var revisionIds = invoice.Revisions.Select(x => x.Id).ToArray();
        var exports = await db.Exports.AsNoTracking().Where(x => revisionIds.Contains(x.RevisionId)).ToListAsync(ct);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(x => x.InvoiceId == id, ct);
        var attempts = job is null ? [] : await db.Attempts.AsNoTracking().Where(x => x.JobId == job.Id).OrderByDescending(x => x.Id).Take(20).ToListAsync(ct);
        await snapshot.CommitAsync(ct);
        return new(invoice, invoice.Revisions.Single(x => x.Number == invoice.CurrentRevision), activities, invoice.Revisions, exports, job, attempts);
    }

    public Task<UploadResult> UploadAsync(Stream source, string filename, string contentType, CancellationToken ct = default, bool live = false)
    {
        if (profile.Enabled) throw new InvoiceException("File uploads are disabled in the public demo. Choose a packaged sample.");
        return IntakeAsync(source, filename, contentType, ct, live);
    }
    public async Task<UploadResult> ImportFixtureAsync(string filename, CancellationToken ct = default)
    {
        if (!profile.Enabled) throw new InvoiceException("Use normal document intake outside the public demo.");
        var fixture = (await new DemoExtractor(paths).FixturesAsync(ct)).SingleOrDefault(f => f.File == filename) ?? throw new InvoiceException("Packaged sample not found.");
        await using var source = File.OpenRead(Path.Combine(paths.Samples, fixture.File));
        return await IntakeAsync(source, fixture.File, filename.EndsWith(".png") ? "image/png" : filename.EndsWith(".jpg") ? "image/jpeg" : "application/pdf", ct, false);
    }
    private async Task<UploadResult> IntakeAsync(Stream source, string filename, string contentType, CancellationToken ct, bool live)
    {
        var user = await access.RequireAsync(owner: live, ct: ct);
        if (live && !options.Ready) throw new InvoiceException("Live extraction is not configured. Use Demo mode or configure the server-side provider.");
        await using var buffer = new MemoryStream();
        var chunk = new byte[81920]; int count;
        while ((count = await source.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + count > UploadLimit) throw new InvoiceException("The document exceeds the 10 MiB upload limit.");
            await buffer.WriteAsync(chunk.AsMemory(0, count), ct);
        }
        var bytes = buffer.ToArray();
        var document = DocumentValidator.Validate(bytes, filename, contentType, ct);

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var intake = profile.Enabled ? await db.Database.BeginTransactionAsync(ct) : null;
        await profile.MutationAsync(db, user, clock, ct);
        var existing = await db.Invoices.SingleOrDefaultAsync(x => x.FileHash == hash && x.WorkspaceId == user.WorkspaceId, ct);
        if (existing is not null)
        {
            Event(db, existing, user, "Duplicate upload", "Opened the existing invoice; no new extraction.");
            await db.SaveChangesAsync(ct); if (intake is not null) await intake.CommitAsync(ct);
            return new(existing.Id, true);
        }
        ct.ThrowIfCancellationRequested();
        if (profile.Enabled && await db.Invoices.CountAsync(i => i.WorkspaceId == user.WorkspaceId, ct) >= DemoOptions.MaxInvoices) throw new InvoiceException("Demo workspace permits eight packaged documents.");
        var invoice = new Invoice
        {
            WorkspaceId = user.WorkspaceId,
            FileHash = hash,
            StoredKey = Guid.NewGuid().ToString("N") + document.Extension,
            OriginalName = Path.GetFileName(filename.Replace('\\', '/'))[..Math.Min(Path.GetFileName(filename.Replace('\\', '/')).Length, 180)],
            PageCount = document.Pages,
            ContentType = document.ContentType, PixelWidth = document.Width, PixelHeight = document.Height,
            ExtractionState = "Queued",
            ExtractionKind = live ? "Live extraction queued · OpenAI" : "Demo extraction queued"
        };
        var revision = new InvoiceRevision { InvoiceId = invoice.Id };
        invoice.Revisions.Add(revision);
        Directory.CreateDirectory(paths.Documents);
        var path = Path.Combine(paths.Documents, invoice.StoredKey);
        db.Invoices.Add(invoice);
        Event(db, invoice, user, "Document received", "Validated document stored outside the web root.");
        db.Jobs.Add(new ExtractionJob { InvoiceId = invoice.Id, RevisionId = revision.Id, ProviderKind = live ? "OpenAI" : "Demo fixture", Model = live ? options.Model : "", ExpectedVersion = invoice.Version, NextAttemptUtc = clock.GetUtcNow().UtcDateTime });
        Event(db, invoice, user, "Extraction queued", live ? "Durable OpenAI job saved with explicit upload consent. No fields extracted yet." : "Durable demo job saved with intake. No fields extracted yet.");
        try { await File.WriteAllBytesAsync(path, bytes, ct); await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            File.Delete(path);
            await using var lookup = await factory.CreateDbContextAsync(ct);
            var duplicate = await lookup.Invoices.AsNoTracking().SingleOrDefaultAsync(x => x.FileHash == hash && x.WorkspaceId == user.WorkspaceId, ct);
            if (duplicate is not null) return new(duplicate.Id, true);
            throw;
        }
        catch { File.Delete(path); throw; }
        if (intake is not null) await intake.CommitAsync(ct);
        return new(invoice.Id, false);
    }

    public async Task<string> SaveAsync(Guid id, Draft input, string expectedVersion, bool approve, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        profile.CheckDraft(input); Money.RequireStorable(input);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await profile.MutationAsync(db, user, clock, ct);
        var invoice = await db.Invoices.Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery().SingleOrDefaultAsync(x => x.Id == id && x.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Invoice not found.");
        CheckVersion(invoice, expectedVersion);
        if (invoice.ExtractionState != "NeedsReview") throw new InvoiceException("Extraction is unfinished. Wait, or choose manual entry before editing or approving.");
        var revision = invoice.Revisions.Single(x => x.Number == invoice.CurrentRevision);
        if (revision.State == "Approved") throw new InvoiceException("Approved content is locked. Reopen it as a new revision to edit.");
        var issues = Money.Validate(input);
        if (approve && issues.Count > 0) throw new InvoiceException("Approval blocked. " + string.Join(" ", issues.Select(x => x.Message)));
        _ = await BusinessReview.ValidateLinksAsync(db, user.WorkspaceId, input, ct);
        BusinessReport? business = null;
        if (approve)
        {
            business = await BusinessReview.EvaluateAsync(db, invoice, input, ct);
            if (business.Warnings.Count > 0)
            {
                if (input.BusinessReviewToken != business.Token) throw new InvoiceException("Approval blocked. Run business checks again; invoice, order, commitments or duplicate warnings changed.");
                if (input.ExceptionReason.Trim().Length is < 10 or > 500) throw new InvoiceException("Approval blocked. Enter an exception reason of 10–500 characters acknowledging the displayed business warnings.");
            }
        }
        db.Lines.RemoveRange(revision.Lines);
        input.Apply(revision);
        db.Lines.AddRange(revision.Lines);
        invoice.Version = Guid.NewGuid().ToString("N");
        if (approve)
        {
            revision.State = "Approved"; revision.ApprovedUtc = clock.GetUtcNow().UtcDateTime;
            db.BusinessReviews.Add(new BusinessReviewSnapshot { RevisionId = revision.Id, ReportJson = JsonSerializer.Serialize(business, BusinessReview.Json),
                ExceptionReason = business!.Warnings.Count > 0 ? input.ExceptionReason.Trim() : "", ReviewedBy = user.Name, ReviewedUtc = clock.GetUtcNow().UtcDateTime });
            Event(db, invoice, user, "Business review recorded", business.Warnings.Count == 0 ? "Business checks passed; approval snapshot frozen." : $"{business.Warnings.Count} warning(s) acknowledged. Reason: {input.ExceptionReason.Trim()}");
            // A snapshot is frozen at approval. Downloading it never rebuilds from the current draft.
            db.Exports.Add(new CsvSnapshot { RevisionId = revision.Id, Content = CsvWriter.Build(revision) });
            Event(db, invoice, user, "Invoice approved", "Validation passed. Revision and CSV snapshot locked.");
        }
        else Event(db, invoice, user, "Draft saved", issues.Count == 0 ? "No validation issues." : $"{issues.Count} validation issue(s) remain.");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Stale(); }
        await tx.CommitAsync(ct);
        return invoice.Version;
    }

    public async Task ReopenAsync(Guid id, string expectedVersion, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await profile.MutationAsync(db, user, clock, ct);
        var invoice = await db.Invoices.Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery().SingleOrDefaultAsync(x => x.Id == id && x.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Invoice not found.");
        CheckVersion(invoice, expectedVersion);
        var current = invoice.Revisions.Single(x => x.Number == invoice.CurrentRevision);
        if (current.State != "Approved") throw new InvoiceException("Only approved invoices can be reopened.");
        if (profile.Enabled && invoice.Revisions.Count >= DemoOptions.MaxRevisions) throw new InvoiceException("Demo invoices permit six revisions.");
        invoice.CurrentRevision++;
        var revision = new InvoiceRevision { InvoiceId = id, Number = invoice.CurrentRevision };
        Draft.From(current).Apply(revision);
        db.Revisions.Add(revision);
        invoice.Revisions.Add(revision); invoice.Version = Guid.NewGuid().ToString("N");
        Event(db, invoice, user, "Reopened for review", "New draft revision created; earlier approved snapshots remain unchanged.");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Stale(); }
        await tx.CommitAsync(ct);
    }

    public async Task<string?> ExportAsync(Guid id, int revisionNumber, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await profile.MutationAsync(db, user, clock, ct);
        var revision = await db.Revisions.AsNoTracking().SingleOrDefaultAsync(x => x.InvoiceId == id && db.Invoices.Any(i => i.Id == x.InvoiceId && i.WorkspaceId == user.WorkspaceId) && x.Number == revisionNumber && x.State == "Approved", ct);
        if (revision is null) return null;
        var snapshot = await db.Exports.AsNoTracking().SingleAsync(x => x.RevisionId == revision.Id, ct);
        db.Activity.Add(new ActivityEvent { InvoiceId = id, Revision = revision.Number, Actor = user.Name, Action = "CSV downloaded", Result = "Immutable approved snapshot returned; no external delivery." });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct); return snapshot.Content;
    }

    private static void CheckVersion(Invoice invoice, string expected) { if (invoice.Version != expected) throw Stale(); }
    private static InvoiceException Stale() => new("This invoice changed in another tab. Your edits are preserved here. Reload the latest version before saving.");
}
