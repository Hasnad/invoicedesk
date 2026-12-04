using InvoiceDesk.Data;
using InvoiceDesk.Features.Purchasing;
using System.Text.Json;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Services;

public class DemoSeeder(IDbContextFactory<InvoiceDb> factory, DemoExtractor extractor, DataPaths paths, ExtractionQueue queue, TimeProvider clock, ExtractionOptions options)
{
    public async Task SeedAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var service = new InvoiceService(factory, paths, clock, options, new SeedAccess(workspaceId));
        foreach (var fixture in (await extractor.FixturesAsync(ct)).Where(x => x.Expected is not null && x.Seed))
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            // Existing records (including edits or reopens) must never be reseeded.
            if (await db.Invoices.AnyAsync(x => x.FileHash == fixture.Sha256 && x.WorkspaceId == workspaceId, ct)) continue;
            await using var file = File.OpenRead(Path.Combine(paths.Samples, fixture.File));
            var result = await service.UploadAsync(file, fixture.File, fixture.File.EndsWith(".png") ? "image/png" : fixture.File.EndsWith(".jpg") ? "image/jpeg" : "application/pdf", ct);
            if (!result.Duplicate) await queue.RunOneAsync(result.Id, ct);
            if (fixture.File == "harbor.pdf" && !result.Duplicate)
            {
                var detail = (await service.GetAsync(result.Id, ct))!;
                await service.SaveAsync(result.Id, Draft.From(detail.Revision), detail.Invoice.Version, true, ct);
            }
        }
        var orderInput = JsonSerializer.Deserialize<OrderInput>(await File.ReadAllTextAsync(Path.Combine(paths.Samples, "purchase-orders", "northstar.json"), ct), BusinessReview.Json)!;
        await using var orderDb = await factory.CreateDbContextAsync(ct);
        if (!await orderDb.PurchaseOrders.AnyAsync(p => p.WorkspaceId == workspaceId && p.NumberKey == BusinessIdentity.Normalize(orderInput.Number), ct))
        {
            try { await new PurchaseOrderService(factory, new SeedAccess(workspaceId), clock).CreateAsync(orderInput, ct); }
            catch (InvoiceException)
            {
                if (!await orderDb.PurchaseOrders.AnyAsync(p => p.WorkspaceId == workspaceId && p.NumberKey == BusinessIdentity.Normalize(orderInput.Number), ct)) throw;
            }
        }
    }
}
