using System.Text;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Purchasing;

public static class BusinessIdentity
{
    // Conservative warning heuristic, not a supplier master-data identity or uniqueness constraint.
    public static string Normalize(string value)
    {
        try
        {
            var result = new StringBuilder();
            foreach (var rune in value.Normalize(NormalizationForm.FormKC).EnumerateRunes())
                if (Rune.IsLetterOrDigit(rune)) result.Append(Rune.ToUpperInvariant(rune));
            return result.ToString();
        }
        catch (ArgumentException) { throw new InvoiceException("Use valid Unicode text for supplier, invoice and order identities."); }
    }
}
public sealed class OrderInput
{
    public string Number { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Currency { get; set; } = "USD";
    public decimal QuantityTolerance { get; set; }
    public decimal PriceTolerance { get; set; }
    public List<OrderLineInput> Lines { get; set; } = [new()];
    public void Validate()
    {
        if (Number.Trim().Length is < 1 or > 80 || BusinessIdentity.Normalize(Number).Length == 0 || SupplierName.Trim().Length is < 1 or > 200 || BusinessIdentity.Normalize(SupplierName).Length == 0)
            throw new InvoiceException("Enter an order number of 1–80 characters and supplier of 1–200 characters, including letters or digits.");
        if (!Money.Currencies.Contains(Currency)) throw new InvoiceException("Choose a supported purchase-order currency.");
        if (!Money.Fits(QuantityTolerance, 10000, 1_000_000m) || !Money.Fits(PriceTolerance, 10000)) throw new InvoiceException("Tolerances must be nonnegative, with up to four decimals; quantity up to 1 million and unit price up to 1 billion.");
        if (Lines.Count is < 1 or > 100) throw new InvoiceException("A purchase order needs 1–100 items.");
        foreach (var line in Lines)
            if (line.ItemCode.Trim().Length is < 1 or > 40 || BusinessIdentity.Normalize(line.ItemCode).Length == 0 || line.Description.Trim().Length is < 1 or > 500 ||
                line.Quantity <= 0 || !Money.Fits(line.Quantity, 10000, 1_000_000m) || !Money.Fits(line.UnitPrice, 10000))
                throw new InvoiceException("Every item needs a code (1–40 characters), description (1–500), positive quantity up to 1 million and nonnegative price up to 1 billion, with up to four decimals.");
        if (Lines.Select(l => BusinessIdentity.Normalize(l.ItemCode)).Distinct().Count() != Lines.Count) throw new InvoiceException("Item codes must be distinct after normalization.");
    }
}
public sealed class OrderLineInput
{
    public string ItemCode { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
}
public sealed class PurchaseOrderService(IDbContextFactory<InvoiceDb> factory, IWorkspaceAccess access, TimeProvider clock)
{
    public async Task<List<PurchaseOrder>> ListAsync(CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        return await db.PurchaseOrders.AsNoTracking().Where(p => p.WorkspaceId == user.WorkspaceId).Include(p => p.Lines.OrderBy(l => l.Position)).AsSingleQuery().OrderByDescending(p => p.CreatedUtc).ThenBy(p => p.Id).ToListAsync(ct);
    }
    public async Task<Guid> CreateAsync(OrderInput input, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(owner: true, ct: ct); input.Validate();
        await using var db = await factory.CreateDbContextAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
        var key = BusinessIdentity.Normalize(input.Number);
        if (await db.PurchaseOrders.AnyAsync(p => p.WorkspaceId == user.WorkspaceId && p.NumberKey == key, ct)) throw new InvoiceException("That purchase-order number already exists in this workspace.");
        var order = new PurchaseOrder { WorkspaceId = user.WorkspaceId, Number = input.Number.Trim(), NumberKey = key, SupplierName = input.SupplierName.Trim(), Currency = input.Currency,
            QuantityTolerance = input.QuantityTolerance, PriceTolerance = input.PriceTolerance, CreatedBy = user.Name, CreatedUtc = clock.GetUtcNow().UtcDateTime };
        order.Lines = input.Lines.Select((l, i) => new PurchaseOrderLine { PurchaseOrderId = order.Id, Position = i, ItemCode = l.ItemCode.Trim(), Description = l.Description.Trim(), Quantity = l.Quantity, UnitPrice = l.UnitPrice }).ToList();
        db.PurchaseOrders.Add(order); db.PurchaseOrderEvents.Add(new() { PurchaseOrderId = order.Id, Actor = user.Name, Action = "Created immutable order terms", OccurredUtc = clock.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return order.Id;
    }
    public async Task ToggleAsync(Guid id, string version, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(owner: true, ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        var order = await db.PurchaseOrders.SingleOrDefaultAsync(p => p.Id == id && p.WorkspaceId == user.WorkspaceId, ct) ?? throw new InvoiceException("Purchase order not found.");
        if (order.Version != version) throw new InvoiceException("Purchase order changed. Refresh before trying again.");
        order.Closed = !order.Closed; order.Version = Guid.NewGuid().ToString("N");
        db.PurchaseOrderEvents.Add(new() { PurchaseOrderId = order.Id, Actor = user.Name, Action = order.Closed ? "Closed to routine matching" : "Reopened for matching", OccurredUtc = clock.GetUtcNow().UtcDateTime });
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { throw new InvoiceException("Purchase order changed. Refresh before trying again."); }
    }
    public async Task<List<PurchaseOrderEvent>> HistoryAsync(Guid id, CancellationToken ct = default)
    {
        var user = await access.RequireAsync(ct: ct); await using var db = await factory.CreateDbContextAsync(ct);
        return await db.PurchaseOrderEvents.AsNoTracking().Where(e => e.PurchaseOrderId == id && db.PurchaseOrders.Any(p => p.Id == e.PurchaseOrderId && p.WorkspaceId == user.WorkspaceId)).OrderByDescending(e => e.Id).Take(50).ToListAsync(ct);
    }
}
