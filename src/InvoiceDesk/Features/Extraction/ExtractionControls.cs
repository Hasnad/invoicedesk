using InvoiceDesk.Data;
using InvoiceDesk.Features.PublicDemo;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Features.Accounts;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Extraction;

public sealed class ExtractionControls(IDbContextFactory<InvoiceDb> factory, TimeProvider clock, IWorkspaceAccess access, DemoOptions? demo = null)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static string Token() => Guid.NewGuid().ToString("N");
    private void Event(InvoiceDb db, Invoice invoice, string action, string result, string actor) => db.Activity.Add(new ActivityEvent
    { InvoiceId = invoice.Id, Revision = invoice.CurrentRevision, Actor = actor, Action = action, Result = result, OccurredUtc = Now });
    public async Task ChangeAsync(Guid invoiceId, string expectedVersion, bool retryJob, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await (demo ?? new()).MutationAsync(db, user, clock, ct);
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == invoiceId && i.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Invoice not found.");
        var job = await db.Jobs.SingleAsync(j => j.InvoiceId == invoiceId, ct);
        if (demo?.Enabled == true && job.ProviderKind != "Demo fixture") throw new InvoiceException("Live extraction is unavailable in the public demo.");
        if (retryJob && job.ProviderKind == "OpenAI" && !user.IsOwner) throw new InvoiceException("Only a workspace owner can retry live extraction.");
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
        Event(db, invoice, retryJob ? "Extraction manually retried" : "Extraction cancelled", retryJob ? "New bounded attempt cycle requested by local operator." : "Lease invalidated. Manual entry enabled; late results will be discarded.", user.Name);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}
