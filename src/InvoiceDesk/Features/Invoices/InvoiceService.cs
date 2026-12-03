using System.Security.Cryptography;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Exports;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig;

namespace InvoiceDesk.Features.Invoices;

public record UploadResult(Guid Id, bool Duplicate);
public record InvoiceDetail(Invoice Invoice, InvoiceRevision Revision, List<ActivityEvent> Activity, List<InvoiceRevision> Revisions, List<CsvSnapshot> Exports, ExtractionJob? Job, List<ExtractionAttempt> Attempts);

public class InvoiceService(IDbContextFactory<InvoiceDb> factory, DataPaths paths, TimeProvider clock)
{
    public const int UploadLimit = 10 * 1024 * 1024;
    private static void Event(InvoiceDb db, Invoice i, string action, string result) =>
        db.Activity.Add(new ActivityEvent { InvoiceId = i.Id, Revision = i.CurrentRevision, Action = action, Result = result });

    public async Task<List<Invoice>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Invoices.AsNoTracking().Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery()
            .OrderByDescending(x => x.ReceivedUtc).ToListAsync(ct);
    }

    public async Task<List<ActivityEvent>> ActivityAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Activity.AsNoTracking().OrderByDescending(x => x.Id).Take(200).ToListAsync(ct);
    }

    public async Task<InvoiceDetail?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Read invoice, job and attempts from one SQLite snapshot while the worker commits.
        await db.Database.OpenConnectionAsync(ct);
        using var snapshot = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await db.Database.UseTransactionAsync(snapshot, ct);
        var invoice = await db.Invoices.AsNoTracking().Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (invoice is null) return null;
        var activities = await db.Activity.AsNoTracking().Where(x => x.InvoiceId == id).OrderByDescending(x => x.Id).Take(100).ToListAsync(ct);
        var revisionIds = invoice.Revisions.Select(x => x.Id).ToArray();
        var exports = await db.Exports.AsNoTracking().Where(x => revisionIds.Contains(x.RevisionId)).ToListAsync(ct);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(x => x.InvoiceId == id, ct);
        var attempts = job is null ? [] : await db.Attempts.AsNoTracking().Where(x => x.JobId == job.Id).OrderByDescending(x => x.Id).Take(20).ToListAsync(ct);
        await snapshot.CommitAsync(ct);
        return new(invoice, invoice.Revisions.Single(x => x.Number == invoice.CurrentRevision), activities, invoice.Revisions, exports, job, attempts);
    }

    public async Task<UploadResult> UploadAsync(Stream source, string filename, string contentType, CancellationToken ct = default)
    {
        if (!Path.GetExtension(filename).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || !contentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvoiceException("M1 accepts PDF files only (.pdf and application/pdf). Images arrive in M2.");
        await using var buffer = new MemoryStream();
        var chunk = new byte[81920]; int count;
        while ((count = await source.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + count > UploadLimit) throw new InvoiceException("The PDF exceeds the 10 MiB upload limit.");
            await buffer.WriteAsync(chunk.AsMemory(0, count), ct);
        }
        var bytes = buffer.ToArray();
        if (bytes.Length < 8 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) throw new InvoiceException("This file does not have a valid PDF signature.");
        int pages;
        try
        {
            using var pdf = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = false });
            pages = pdf.NumberOfPages;
            if (pages is < 1 or > 10) throw new InvoiceException("Use a PDF with 1–10 pages.");
            foreach (var page in pdf.GetPages()) _ = page.Width; // Force all page objects to parse before accepting.
        }
        catch (InvoiceException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        { throw new InvoiceException("The PDF is malformed, encrypted, or cannot be read safely. Use an unencrypted PDF."); }

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await db.Invoices.SingleOrDefaultAsync(x => x.FileHash == hash, ct);
        if (existing is not null)
        {
            Event(db, existing, "Duplicate upload", "Opened the existing invoice; no new extraction.");
            await db.SaveChangesAsync(ct);
            return new(existing.Id, true);
        }
        ct.ThrowIfCancellationRequested();
        var invoice = new Invoice
        {
            FileHash = hash,
            StoredKey = Guid.NewGuid().ToString("N") + ".pdf",
            OriginalName = Path.GetFileName(filename.Replace('\\', '/'))[..Math.Min(Path.GetFileName(filename.Replace('\\', '/')).Length, 180)],
            PageCount = pages,
            ExtractionState = "Queued",
            ExtractionKind = "Demo extraction queued"
        };
        var revision = new InvoiceRevision { InvoiceId = invoice.Id };
        invoice.Revisions.Add(revision);
        Directory.CreateDirectory(paths.Documents);
        var path = Path.Combine(paths.Documents, invoice.StoredKey);
        db.Invoices.Add(invoice);
        Event(db, invoice, "PDF received", "Validated PDF stored outside the web root.");
        db.Jobs.Add(new ExtractionJob { InvoiceId = invoice.Id, RevisionId = revision.Id, ExpectedVersion = invoice.Version, NextAttemptUtc = clock.GetUtcNow().UtcDateTime });
        Event(db, invoice, "Extraction queued", "Durable demo job saved with intake. No fields extracted yet.");
        try { await File.WriteAllBytesAsync(path, bytes, ct); await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            File.Delete(path);
            await using var lookup = await factory.CreateDbContextAsync(ct);
            var duplicate = await lookup.Invoices.AsNoTracking().SingleOrDefaultAsync(x => x.FileHash == hash, ct);
            if (duplicate is not null) return new(duplicate.Id, true);
            throw;
        }
        catch { File.Delete(path); throw; }
        return new(invoice.Id, false);
    }

    public async Task<string> SaveAsync(Guid id, Draft input, string expectedVersion, bool approve, CancellationToken ct = default)
    {
        Money.RequireStorable(input);
        await using var db = await factory.CreateDbContextAsync(ct);
        var invoice = await db.Invoices.Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery().SingleAsync(x => x.Id == id, ct);
        CheckVersion(invoice, expectedVersion);
        if (invoice.ExtractionState != "NeedsReview") throw new InvoiceException("Extraction is unfinished. Wait, or choose manual entry before editing or approving.");
        var revision = invoice.Revisions.Single(x => x.Number == invoice.CurrentRevision);
        if (revision.State == "Approved") throw new InvoiceException("Approved content is locked. Reopen it as a new revision to edit.");
        var issues = Money.Validate(input);
        if (approve && issues.Count > 0) throw new InvoiceException("Approval blocked. " + string.Join(" ", issues.Select(x => x.Message)));
        db.Lines.RemoveRange(revision.Lines);
        input.Apply(revision);
        db.Lines.AddRange(revision.Lines);
        invoice.Version = Guid.NewGuid().ToString("N");
        if (approve)
        {
            revision.State = "Approved"; revision.ApprovedUtc = DateTime.UtcNow;
            // A snapshot is frozen at approval. Downloading it never rebuilds from the current draft.
            db.Exports.Add(new CsvSnapshot { RevisionId = revision.Id, Content = CsvWriter.Build(revision) });
            Event(db, invoice, "Invoice approved", "Validation passed. Revision and CSV snapshot locked.");
        }
        else Event(db, invoice, "Draft saved", issues.Count == 0 ? "No validation issues." : $"{issues.Count} validation issue(s) remain.");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Stale(); }
        return invoice.Version;
    }

    public async Task ReopenAsync(Guid id, string expectedVersion, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var invoice = await db.Invoices.Include(x => x.Revisions).ThenInclude(x => x.Lines).AsSingleQuery().SingleAsync(x => x.Id == id, ct);
        CheckVersion(invoice, expectedVersion);
        var current = invoice.Revisions.Single(x => x.Number == invoice.CurrentRevision);
        if (current.State != "Approved") throw new InvoiceException("Only approved invoices can be reopened.");
        invoice.CurrentRevision++;
        var revision = new InvoiceRevision { InvoiceId = id, Number = invoice.CurrentRevision };
        Draft.From(current).Apply(revision);
        db.Revisions.Add(revision);
        invoice.Revisions.Add(revision); invoice.Version = Guid.NewGuid().ToString("N");
        Event(db, invoice, "Reopened for review", "New draft revision created; earlier approved snapshots remain unchanged.");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Stale(); }
    }

    public async Task<string?> ExportAsync(Guid id, int revisionNumber, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var revision = await db.Revisions.AsNoTracking().SingleOrDefaultAsync(x => x.InvoiceId == id && x.Number == revisionNumber && x.State == "Approved", ct);
        if (revision is null) return null;
        var snapshot = await db.Exports.AsNoTracking().SingleAsync(x => x.RevisionId == revision.Id, ct);
        db.Activity.Add(new ActivityEvent { InvoiceId = id, Revision = revision.Number, Action = "CSV downloaded", Result = "Immutable approved snapshot returned; no external delivery." });
        await db.SaveChangesAsync(ct);
        return snapshot.Content;
    }

    private static void CheckVersion(Invoice invoice, string expected) { if (invoice.Version != expected) throw Stale(); }
    private static InvoiceException Stale() => new("This invoice changed in another tab. Your edits are preserved here. Reload the latest version before saving.");
}
