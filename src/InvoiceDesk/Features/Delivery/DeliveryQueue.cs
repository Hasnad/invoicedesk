using InvoiceDesk.Data;
using InvoiceDesk.Features.Extraction;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Delivery;

public sealed class DeliveryQueue(IDbContextFactory<InvoiceDb> factory, IWebhookSender sender, TimeProvider clock, ExtractionRetryPolicy retry)
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    public const int MaxAttempts = 4;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    public async Task<ExportDelivery?> ClaimAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = Now;
        var delivery = await db.Deliveries.Where(d => (d.State == "Queued" && d.NextAttemptUtc <= now) || (d.State == "Processing" && d.LeaseExpiresUtc <= now))
            .OrderBy(d => d.NextAttemptUtc).ThenBy(d => d.Id).FirstOrDefaultAsync(ct);
        if (delivery is null) return null;
        var token = Guid.NewGuid().ToString("N");
        var claimed = await db.Deliveries.Where(d => d.Id == delivery.Id && d.LeaseToken == delivery.LeaseToken &&
            ((d.State == "Queued" && d.NextAttemptUtc <= now) || (d.State == "Processing" && d.LeaseExpiresUtc <= now)))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LeaseToken, token), ct);
        if (claimed != 1) return null;
        delivery.LeaseToken = token;
        foreach (var attempt in await db.DeliveryAttempts.Where(a => a.DeliveryId == delivery.Id && a.EndedUtc == null).ToListAsync(ct))
        { attempt.EndedUtc = now; attempt.ResultCode = "LeaseExpired"; }
        var destination = await db.Destinations.SingleAsync(d => d.Id == delivery.DestinationId, ct);
        var invoice = await db.Invoices.SingleAsync(i => i.Id == delivery.InvoiceId, ct);
        if (!destination.Enabled || destination.WorkspaceId != invoice.WorkspaceId || delivery.Attempts >= MaxAttempts)
        {
            delivery.State = "Failed"; delivery.LeaseExpiresUtc = null;
            delivery.ErrorCode = !destination.Enabled ? "DestinationDisabled" : "AttemptLimit";
            await Event(db, delivery, "Webhook failed", delivery.ErrorCode, ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return null;
        }
        delivery.Attempts++; delivery.State = "Processing"; delivery.ErrorCode = ""; delivery.LeaseExpiresUtc = now + LeaseDuration;
        db.DeliveryAttempts.Add(new DeliveryAttempt { DeliveryId = delivery.Id, LeaseToken = token, StartedUtc = now });
        await Event(db, delivery, "Webhook sending", $"Attempt {delivery.Attempts} of {MaxAttempts} with the stable delivery key.", ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return delivery;
    }
    public async Task<bool> CompleteAsync(ExportDelivery claim, DeliveryResult result, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = Now;
        var delivery = await db.Deliveries.SingleOrDefaultAsync(d => d.Id == claim.Id && d.State == "Processing" && d.LeaseToken == claim.LeaseToken && d.LeaseExpiresUtc > now, ct);
        if (delivery is null) return false;
        var attempt = await db.DeliveryAttempts.SingleAsync(a => a.DeliveryId == delivery.Id && a.LeaseToken == delivery.LeaseToken, ct);
        attempt.EndedUtc = now; attempt.ResultCode = result.Code; attempt.StatusCode = result.StatusCode; delivery.LeaseExpiresUtc = null;
        if (result.Success) { delivery.State = "Delivered"; delivery.DeliveredUtc = now; delivery.ErrorCode = ""; }
        else
        {
            delivery.State = result.Transient && delivery.Attempts < MaxAttempts ? "Queued" : "Failed"; delivery.ErrorCode = result.Code;
            delivery.NextAttemptUtc = now + (result.RetryAfter ?? retry.Delay(delivery.Attempts));
        }
        await Event(db, delivery, result.Success ? "Webhook delivered" : delivery.State == "Queued" ? "Webhook retry scheduled" : "Webhook failed", result.Code, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
    }
    private async Task Event(InvoiceDb db, ExportDelivery delivery, string action, string result, CancellationToken ct)
    {
        var revision = await db.Revisions.SingleAsync(r => r.Id == delivery.RevisionId, ct);
        db.Activity.Add(new ActivityEvent { InvoiceId = delivery.InvoiceId, Revision = revision.Number, Actor = "Webhook worker", Action = action, Result = result, OccurredUtc = Now });
    }
    public async Task<bool> RunOneAsync(CancellationToken ct = default)
    {
        var claim = await ClaimAsync(ct); if (claim is null) return false;
        DeliveryResult result;
        try { result = await sender.SendAsync(claim, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { result = new(false, true, "TransportUnavailable"); }
        await CompleteAsync(claim, result, ct); return true;
    }
}
public sealed class DeliveryWorker(DeliveryQueue queue, ILogger<DeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { if (await queue.RunOneAsync(stoppingToken)) continue; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Webhook queue operation failed; durable work remains recoverable."); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
