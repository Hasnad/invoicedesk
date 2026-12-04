using System.Text;
using InvoiceDesk.Features.PublicDemo;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Delivery;

public record DeliveryHistory(List<ExportDelivery> Deliveries, List<DeliveryAttempt> Attempts);
public sealed class WebhookService(IDbContextFactory<InvoiceDb> factory, IWorkspaceAccess access, DestinationPolicy policy,
    WebhookOptions options, DemoExtractor fixtures, TimeProvider clock, DemoOptions? demo = null)
{
    public async Task<List<WebhookDestination>> DestinationsAsync(CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Destinations.AsNoTracking().Where(d => d.WorkspaceId == user.WorkspaceId).OrderBy(d => d.Name).ToListAsync(ct);
    }
    public async Task AddDestinationAsync(string name, string url, string keyName, CancellationToken ct = default)
    {
        (demo ?? new()).BlockExternal();
        var user = await access.RequireAsync(owner: true, ct: ct);
        if (name.Trim().Length is < 1 or > 80 || !options.HasKey(keyName)) throw new InvoiceException("Enter a name of 1–80 characters and a configured signing key alias.");
        var uri = policy.Validate(url); await policy.ResolveAsync(uri, ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        db.Destinations.Add(new WebhookDestination { WorkspaceId = user.WorkspaceId, Name = name.Trim(), Url = uri.AbsoluteUri, KeyName = keyName });
        await db.SaveChangesAsync(ct);
    }
    public async Task ToggleAsync(Guid id, string version, CancellationToken ct = default)
    {
        (demo ?? new()).BlockExternal();
        var user = await access.RequireAsync(owner: true, ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        var destination = await db.Destinations.SingleOrDefaultAsync(d => d.Id == id && d.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Destination not found.");
        if (destination.Version != version) throw new InvoiceException("Destination changed. Refresh before trying again.");
        destination.Enabled = !destination.Enabled; destination.Version = Guid.NewGuid().ToString("N");
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { throw new InvoiceException("Destination changed. Refresh before trying again."); }
    }
    public async Task<Guid> QueueAsync(Guid invoiceId, int revisionNumber, Guid destinationId, CancellationToken ct = default)
    {
        (demo ?? new()).BlockExternal();
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == invoiceId && i.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Invoice not found.");
        var destination = await db.Destinations.SingleOrDefaultAsync(d => d.Id == destinationId && d.WorkspaceId == user.WorkspaceId && d.Enabled, ct) ?? throw new InvoiceException("Enabled destination not found.");
        var uri = policy.Validate(destination.Url);
        if (!options.HasKey(destination.KeyName)) throw new InvoiceException("The destination signing key is unavailable.");
        if (policy.IsCompose(uri) && !(await fixtures.FixturesAsync(ct)).Any(f => f.Sha256 == invoice.FileHash)) throw new InvoiceException("The local sample receiver accepts packaged synthetic documents only.");
        var revision = await db.Revisions.Include(r => r.Lines).SingleOrDefaultAsync(r => r.InvoiceId == invoiceId && r.Number == revisionNumber && r.State == "Approved", ct) ?? throw new InvoiceException("Only approved revisions can be delivered.");
        var existing = await db.Deliveries.SingleOrDefaultAsync(d => d.RevisionId == revision.Id && d.DestinationId == destinationId, ct);
        if (existing is not null) return existing.Id;
        var delivery = new ExportDelivery { InvoiceId = invoiceId, RevisionId = revision.Id, DestinationId = destinationId,
            DestinationUrl = destination.Url, KeyName = destination.KeyName, CreatedUtc = clock.GetUtcNow().UtcDateTime, NextAttemptUtc = clock.GetUtcNow().UtcDateTime };
        delivery.PayloadJson = WebhookProtocol.Payload(delivery.Id, invoice, revision);
        if (Encoding.UTF8.GetByteCount(delivery.PayloadJson) > WebhookProtocol.MaxPayloadBytes) throw new InvoiceException("The export payload exceeds the 512 KiB limit.");
        delivery.PayloadHash = WebhookProtocol.Hash(delivery.PayloadJson); db.Deliveries.Add(delivery);
        db.Activity.Add(new ActivityEvent { InvoiceId = invoiceId, Revision = revision.Number, Actor = user.Name,
            Action = "Webhook queued", Result = "Approved revision snapshot and stable delivery key persisted. At-least-once delivery; receiver deduplication required." });
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return delivery.Id;
    }
    public async Task<DeliveryHistory> HistoryAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        var deliveries = await db.Deliveries.AsNoTracking().Where(d => d.InvoiceId == invoiceId && db.Invoices.Any(i => i.Id == d.InvoiceId && i.WorkspaceId == user.WorkspaceId)).OrderByDescending(d => d.CreatedUtc).ToListAsync(ct);
        var ids = deliveries.Select(d => d.Id).ToArray();
        var attempts = await db.DeliveryAttempts.AsNoTracking().Where(a => ids.Contains(a.DeliveryId)).OrderByDescending(a => a.Id).Take(50).ToListAsync(ct);
        return new(deliveries, attempts);
    }
    public async Task<string> PayloadAsync(Guid id, CancellationToken ct = default)
    {
        (demo ?? new()).BlockExternal();
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Deliveries.Where(d => d.Id == id && db.Invoices.Any(i => i.Id == d.InvoiceId && i.WorkspaceId == user.WorkspaceId))
            .Select(d => d.PayloadJson).SingleOrDefaultAsync(ct) ?? throw new InvoiceException("Delivery not found.");
    }
    public async Task RetryAsync(Guid deliveryId, CancellationToken ct = default)
    {
        (demo ?? new()).BlockExternal();
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var delivery = await db.Deliveries.SingleOrDefaultAsync(d => d.Id == deliveryId && db.Invoices.Any(i => i.Id == d.InvoiceId && i.WorkspaceId == user.WorkspaceId), ct) ?? throw new InvoiceException("Delivery not found.");
        var destination = await db.Destinations.SingleAsync(d => d.Id == delivery.DestinationId, ct);
        if (delivery.State != "Failed" || !destination.Enabled) throw new InvoiceException("Only failed deliveries to an enabled destination can be retried.");
        policy.Validate(delivery.DestinationUrl);
        if (!options.HasKey(delivery.KeyName)) throw new InvoiceException("Restore the configured signing key before retrying.");
        delivery.State = "Queued"; delivery.Attempts = 0; delivery.ErrorCode = ""; delivery.LeaseToken = Guid.NewGuid().ToString("N"); delivery.LeaseExpiresUtc = null; delivery.NextAttemptUtc = clock.GetUtcNow().UtcDateTime;
        var revision = await db.Revisions.SingleAsync(r => r.Id == delivery.RevisionId, ct);
        db.Activity.Add(new ActivityEvent { InvoiceId = delivery.InvoiceId, Revision = revision.Number, Actor = user.Name, Action = "Webhook manually retried", Result = "Same immutable payload and idempotency key; new bounded retry cycle." });
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}
