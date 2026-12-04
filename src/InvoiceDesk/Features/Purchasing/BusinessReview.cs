using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Invoices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Purchasing;

public record BusinessWarning(string Code, string Message);
public record DuplicateCandidate(Guid InvoiceId, int Revision, string Supplier, string Number, string Currency, decimal? Total, string State);
public record MatchedItem(int InvoiceLine, string Description, string ItemCode, decimal OrderedQuantity, decimal PreviouslyApproved, decimal ThisInvoiceQuantity, decimal QuantityLimit,
    decimal? InvoiceUnitPrice, decimal OrderUnitPrice, string InvoiceCurrency, string OrderCurrency);
public record BusinessReport(Guid? OrderId, string OrderNumber, decimal QuantityTolerance, decimal PriceTolerance,
    List<BusinessWarning> Warnings, List<string> UnbilledItems, List<MatchedItem> Items, List<DuplicateCandidate> Duplicates, string Token);

public static class BusinessReview
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 20 };
    public static async Task<PurchaseOrder?> ValidateLinksAsync(InvoiceDb db, Guid workspaceId, Draft draft, CancellationToken ct)
    {
        if (draft.Lines.Count > 100) throw new InvoiceException("Use at most 100 invoice lines.");
        if (draft.PurchaseOrderId is null)
        {
            if (draft.Lines.Any(l => l.PurchaseOrderLineId is not null)) throw new InvoiceException("Choose a purchase order before mapping its items.");
            return null;
        }
        var order = await db.PurchaseOrders.AsNoTracking().Include(p => p.Lines).AsSingleQuery().SingleOrDefaultAsync(p => p.Id == draft.PurchaseOrderId && p.WorkspaceId == workspaceId, ct) ?? throw new InvoiceException("Purchase order not found in this workspace.");
        if (draft.Lines.Any(l => l.PurchaseOrderLineId is Guid id && !order.Lines.Any(p => p.Id == id))) throw new InvoiceException("An item mapping does not belong to the selected purchase order.");
        return order;
    }
    public static async Task<BusinessReport> EvaluateAsync(InvoiceDb db, Invoice invoice, Draft draft, CancellationToken ct)
    {
        Money.RequireStorable(draft);
        var order = await ValidateLinksAsync(db, invoice.WorkspaceId, draft, ct);
        List<BusinessWarning> warnings = []; List<MatchedItem> items = []; List<string> unbilled = [];
        var supplierKey = BusinessIdentity.Normalize(draft.SupplierName); var numberKey = BusinessIdentity.Normalize(draft.InvoiceNumber);
        if (supplierKey.Length == 0 || numberKey.Length == 0) warnings.Add(new("IdentityUnclear", "Supplier and invoice number need letters or digits for business duplicate checks."));
        var others = await db.Revisions.AsNoTracking().Where(r => r.InvoiceId != invoice.Id && db.Invoices.Any(i => i.Id == r.InvoiceId && i.WorkspaceId == invoice.WorkspaceId && i.FileHash != invoice.FileHash &&
            (r.Number == i.CurrentRevision || r.State == "Approved"))).OrderBy(r => r.InvoiceId).ThenByDescending(r => r.Number)
            .Select(r => new DuplicateCandidate(r.InvoiceId, r.Number, r.SupplierName, r.InvoiceNumber, r.Currency, r.Total, r.State)).ToListAsync(ct);
        var duplicates = supplierKey.Length == 0 || numberKey.Length == 0 ? [] : others.Where(r => BusinessIdentity.Normalize(r.Supplier) == supplierKey && BusinessIdentity.Normalize(r.Number) == numberKey).DistinctBy(r => r.InvoiceId).ToList();
        if (duplicates.Count > 0) warnings.Add(new("BusinessDuplicate", $"{duplicates.Count} other document(s) have the same normalized supplier and invoice number. Different source bytes do not establish a different bill."));
        if (order is not null)
        {
            var sameCurrency = string.Equals(draft.Currency.Trim(), order.Currency, StringComparison.OrdinalIgnoreCase);
            if (order.Closed) warnings.Add(new("OrderClosed", "The purchase order is closed to routine matching."));
            if (BusinessIdentity.Normalize(order.SupplierName) != supplierKey) warnings.Add(new("SupplierMismatch", $"Invoice supplier differs from purchase order supplier {order.SupplierName}."));
            if (!sameCurrency) warnings.Add(new("CurrencyMismatch", $"Invoice {draft.Currency} differs from order {order.Currency}. Prices are not compared and no currency conversion is performed."));
            // A reopened invoice keeps its latest approved commitment until replacement approval.
            // Reapproval replaces that invoice's contribution rather than counting every revision.
            var commitments = await db.Revisions.AsNoTracking().Where(r => r.InvoiceId != invoice.Id && r.State == "Approved" && r.PurchaseOrderId == order.Id &&
                db.Invoices.Any(i => i.Id == r.InvoiceId && i.WorkspaceId == invoice.WorkspaceId) &&
                !db.Revisions.Any(newer => newer.InvoiceId == r.InvoiceId && newer.State == "Approved" && newer.Number > r.Number))
                .SelectMany(r => r.Lines).Where(l => l.PurchaseOrderLineId != null).Select(l => new { l.PurchaseOrderLineId, l.Quantity }).ToListAsync(ct);
            var unmapped = draft.Lines.Select((l, i) => (Line: l, Number: i + 1)).Where(x => x.Line.PurchaseOrderLineId is null).ToList();
            foreach (var missing in unmapped) warnings.Add(new("UnmatchedItem", $"Invoice line {missing.Number} ({missing.Line.Description}) has no purchase-order item mapping."));
            foreach (var line in order.Lines.OrderBy(l => l.Position))
            {
                var mapped = draft.Lines.Select((l, i) => (Line: l, Number: i + 1)).Where(x => x.Line.PurchaseOrderLineId == line.Id).ToList();
                if (mapped.Count == 0) { unbilled.Add($"{line.ItemCode} · {line.Description} (not billed on this invoice)"); continue; }
                var previous = commitments.Where(l => l.PurchaseOrderLineId == line.Id).Sum(l => l.Quantity ?? 0);
                var quantity = mapped.Sum(x => x.Line.Quantity ?? 0); var limit = line.Quantity + order.QuantityTolerance;
                if (previous + quantity > limit) warnings.Add(new("OverQuantity", $"Item {line.ItemCode}: {previous:0.####} previously approved + {quantity:0.####} on this invoice exceeds {line.Quantity:0.####} ordered + {order.QuantityTolerance:0.####} tolerance."));
                foreach (var entry in mapped)
                {
                    var price = entry.Line.UnitPrice;
                    if (sameCurrency && price is decimal p && Math.Abs(p - line.UnitPrice) > order.PriceTolerance)
                        warnings.Add(new(p > line.UnitPrice ? "OverPrice" : "PriceDifference", $"Invoice line {entry.Number} ({line.ItemCode}): unit price {p:0.####} differs from {line.UnitPrice:0.####} {order.Currency} by more than {order.PriceTolerance:0.####}."));
                    items.Add(new(entry.Number, entry.Line.Description, line.ItemCode, line.Quantity, previous, quantity, limit, price, line.UnitPrice, draft.Currency, order.Currency));
                }
            }
        }
        var report = new BusinessReport(order?.Id, order?.Number ?? "", order?.QuantityTolerance ?? 0, order?.PriceTolerance ?? 0, warnings, unbilled, items, duplicates, "");
        var fingerprint = JsonSerializer.Serialize(new { invoice.Id, invoice.Version, draft, draft.PurchaseOrderId, mappings = draft.Lines.Select(l => l.PurchaseOrderLineId), orderVersion = order?.Version, report }, Json);
        return report with { Token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint))) };
    }
}

public sealed class BusinessReviewService(IDbContextFactory<InvoiceDb> factory, IWorkspaceAccess access)
{
    public async Task<BusinessReport> PreviewAsync(Guid id, Draft draft, string version, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        await db.Database.OpenConnectionAsync(ct); using var snapshot = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true); await db.Database.UseTransactionAsync(snapshot, ct);
        var invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Invoice not found.");
        if (invoice.Version != version) throw new InvoiceException("This invoice changed in another tab. Reload before running business checks.");
        var report = await BusinessReview.EvaluateAsync(db, invoice, draft, ct); await snapshot.CommitAsync(ct); return report;
    }
    public async Task<List<BusinessReviewSnapshot>> HistoryAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        return await db.BusinessReviews.AsNoTracking().Where(s => db.Revisions.Any(r => r.Id == s.RevisionId && r.InvoiceId == invoiceId &&
            db.Invoices.Any(i => i.Id == invoiceId && i.WorkspaceId == user.WorkspaceId))).OrderByDescending(s => s.ReviewedUtc).ToListAsync(ct);
    }
    public async Task<BusinessReviewSnapshot?> SnapshotAsync(Guid invoiceId, int revision, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        return await db.BusinessReviews.AsNoTracking().SingleOrDefaultAsync(s => db.Revisions.Any(r => r.Id == s.RevisionId && r.InvoiceId == invoiceId && r.Number == revision &&
            db.Invoices.Any(i => i.Id == invoiceId && i.WorkspaceId == user.WorkspaceId)), ct);
    }
}
