using System.Net;
using System.Text.Json;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Features.Purchasing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using InvoiceDesk.Services;
using InvoiceDesk.Features.Extraction;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceDesk.Tests;

public class PurchasingTests
{
    private static PurchaseOrderService Orders(Store s, TestAccess? access = null) => new(s, access ?? new(), TimeProvider.System);
    private static BusinessReviewService Reviews(Store s, TestAccess? access = null) => new(s, access ?? new());
    private static OrderInput Input(string currency = "USD", decimal quantity = 2, decimal price = 10) => new()
    {
        Number = "PO-001", SupplierName = "Fictional Works", Currency = currency,
        Lines = [new() { ItemCode = "SERVICE", Description = "Consulting", Quantity = quantity, UnitPrice = price }]
    };
    private static async Task<PurchaseOrder> Order(Store s, OrderInput? input = null)
    {
        var service = Orders(s); var id = await service.CreateAsync(input ?? Input()); return (await service.ListAsync()).Single(p => p.Id == id);
    }
    private static Draft DraftFor(PurchaseOrder? order = null, string number = "INV-001", decimal quantity = 1, decimal price = 10)
    {
        var draft = RulesTests.Valid(); draft.InvoiceNumber = number; draft.Lines[0].Quantity = quantity; draft.Lines[0].UnitPrice = price; draft.Lines[0].LineTotal = Money.Round(quantity * price);
        draft.Subtotal = draft.Total = draft.Lines[0].LineTotal; draft.PurchaseOrderId = order?.Id; draft.Lines[0].PurchaseOrderLineId = order?.Lines[0].Id; return draft;
    }
    private static async Task<string> AcknowledgeAndApprove(Store s, Guid id, Draft draft, string version, string reason = "Reviewed against supporting synthetic records.")
    {
        var report = await Reviews(s).PreviewAsync(id, draft, version); draft.BusinessReviewToken = report.Token; draft.ExceptionReason = reason;
        return await s.Service.SaveAsync(id, draft, version, true);
    }

    [Theory]
    [InlineData(" Northstar   Studio ", "NORTHSTARSTUDIO")]
    [InlineData("ＮＳ－２０２６－１０４", "NS2026104")]
    [InlineData("ns / 2026.104", "NS2026104")]
    [InlineData("Café & Co.", "CAFÉCO")]
    [InlineData("---", "")]
    public void IdentityWarningsUseDocumentedUnicodeAndPunctuationNormalization(string value, string expected) => Assert.Equal(expected, BusinessIdentity.Normalize(value));

    [Theory]
    [InlineData("0.1000", "0.0050", false)]
    [InlineData("0.1001", "0.0050", true)]
    [InlineData("0.1000", "0.0051", true)]
    public async Task ToleranceBoundaryIsInclusiveWithoutRoundingAwayDifferences(string quantityExtra, string priceExtra, bool warning)
    {
        await using var s = new Store(); await s.Init(); var input = Input(quantity: 1); input.QuantityTolerance = 0.1m; input.PriceTolerance = 0.005m;
        var order = await Order(s, input); var upload = await s.Upload(); var detail = (await s.Service.GetAsync(upload.Id))!;
        var draft = DraftFor(order, quantity: 1 + decimal.Parse(quantityExtra, System.Globalization.CultureInfo.InvariantCulture), price: 10 + decimal.Parse(priceExtra, System.Globalization.CultureInfo.InvariantCulture));
        var report = await Reviews(s).PreviewAsync(upload.Id, draft, detail.Invoice.Version);
        Assert.Equal(warning, report.Warnings.Any()); Assert.Equal(draft.Total, draft.Lines[0].LineTotal); Assert.Equal(10m, report.Items[0].OrderUnitPrice);
    }

    [Fact]
    public async Task CurrencyMismatchNeverComparesOrConvertsUnitPrices()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s, Input("EUR")); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!;
        var draft = DraftFor(order, price: 50); var report = await Reviews(s).PreviewAsync(upload.Id, draft, d.Invoice.Version);
        Assert.Contains(report.Warnings, w => w.Code == "CurrencyMismatch"); Assert.DoesNotContain(report.Warnings, w => w.Code is "OverPrice" or "PriceDifference");
        Assert.Equal("USD", report.Items[0].InvoiceCurrency); Assert.Equal("EUR", report.Items[0].OrderCurrency); Assert.Equal(50m, draft.Total);
    }

    [Fact]
    public async Task MappingAggregatesQuantitiesAndMakesUnmatchedAndMissingItemsVisible()
    {
        await using var s = new Store(); await s.Init(); var input = Input(quantity: 1); input.Lines.Add(new() { ItemCode = "OTHER", Description = "Another item", Quantity = 3, UnitPrice = 5 });
        var order = await Order(s, input); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!; var draft = DraftFor(order, quantity: 0.6m);
        draft.Lines.Add(new() { Description = "Second portion", Quantity = 0.6m, UnitPrice = 10, LineTotal = 6, PurchaseOrderLineId = order.Lines[0].Id }); draft.Total = draft.Subtotal = 12;
        var report = await Reviews(s).PreviewAsync(upload.Id, draft, d.Invoice.Version);
        Assert.Contains(report.Warnings, w => w.Code == "OverQuantity"); Assert.Single(report.UnbilledItems); Assert.All(report.Items, row => Assert.Equal(1.2m, row.ThisInvoiceQuantity));
        draft.Lines[1].PurchaseOrderLineId = null; report = await Reviews(s).PreviewAsync(upload.Id, draft, d.Invoice.Version);
        Assert.Contains(report.Warnings, w => w.Code == "UnmatchedItem"); Assert.DoesNotContain(report.Warnings, w => w.Code == "OverQuantity");
    }

    [Fact]
    public async Task PartialInvoiceAndWithinToleranceUnderpriceAreAccepted()
    {
        await using var s = new Store(); await s.Init(); var input = Input(quantity: 4); input.PriceTolerance = 0.1m; input.Lines.Add(new() { ItemCode = "LATER", Description = "Later shipment", Quantity = 1, UnitPrice = 5 });
        var order = await Order(s, input); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!; var draft = DraftFor(order, price: 9.9m);
        var report = await Reviews(s).PreviewAsync(upload.Id, draft, d.Invoice.Version); Assert.Empty(report.Warnings); Assert.Single(report.UnbilledItems);
        await s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, true); Assert.Equal(9.9m, (await s.Service.GetAsync(upload.Id))!.Revision.Total);
    }

    [Fact]
    public async Task WarningsRequireCurrentAssessmentAndReasonAndNeverOverrideArithmetic()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s, Input(quantity: 1)); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!; var draft = DraftFor(order, quantity: 2);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, true));
        var report = await Reviews(s).PreviewAsync(upload.Id, draft, d.Invoice.Version); draft.BusinessReviewToken = report.Token;
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, true));
        draft.ExceptionReason = "Approved synthetic additional quantity."; draft.Total = 21;
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, true));
        draft.Total = draft.Subtotal = 30; draft.Lines[0].Quantity = 3; draft.Lines[0].LineTotal = 30;
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, true));
        Assert.Empty(await Reviews(s).HistoryAsync(upload.Id)); Assert.Empty((await s.Service.GetAsync(upload.Id))!.Exports);
        await AcknowledgeAndApprove(s, upload.Id, draft, d.Invoice.Version);
        var snapshot = (await Reviews(s).SnapshotAsync(upload.Id, 1))!; Assert.NotEmpty(snapshot.ExceptionReason);
        Assert.Contains((await s.Service.GetAsync(upload.Id))!.Activity, a => a.Action == "Business review recorded" && a.Result.Contains(snapshot.ExceptionReason));
        await using var db = s.CreateDbContext(); await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE BusinessReviews SET ExceptionReason='changed' WHERE RevisionId={snapshot.RevisionId}"));
    }

    [Fact]
    public async Task ConcurrentApprovalsCannotBothConsumeTheSameRemainingQuantityWithoutAcknowledgement()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s, Input(quantity: 1)); var a = await s.Upload(); var b = await s.Upload("unknown.pdf");
        var da = (await s.Service.GetAsync(a.Id))!; var db = (await s.Service.GetAsync(b.Id))!; var ia = DraftFor(order, "ONE"); var ib = DraftFor(order, "TWO");
        ia.BusinessReviewToken = (await Reviews(s).PreviewAsync(a.Id, ia, da.Invoice.Version)).Token; ib.BusinessReviewToken = (await Reviews(s).PreviewAsync(b.Id, ib, db.Invoice.Version)).Token;
        async Task<bool> Approve(Guid id, Draft input, string version) { try { await s.Service.SaveAsync(id, input, version, true); return true; } catch (InvoiceException) { return false; } }
        var successes = await Task.WhenAll(Task.Run(() => Approve(a.Id, ia, da.Invoice.Version)), Task.Run(() => Approve(b.Id, ib, db.Invoice.Version)));
        Assert.Single(successes, result => result); await using var data = s.CreateDbContext(); Assert.Equal(1, await data.BusinessReviews.CountAsync()); Assert.Equal(1, await data.Exports.CountAsync());
    }

    [Fact]
    public async Task ReopenRetainsCommitmentAndReapprovalReplacesInsteadOfDoubleCounting()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s); var a = await s.Upload(); var b = await s.Upload("unknown.pdf"); var da = (await s.Service.GetAsync(a.Id))!; var db = (await s.Service.GetAsync(b.Id))!;
        await AcknowledgeAndApprove(s, a.Id, DraftFor(order, "A"), da.Invoice.Version); var frozen = (await Reviews(s).SnapshotAsync(a.Id, 1))!.ReportJson; var csv = await s.Service.ExportAsync(a.Id, 1);
        da = (await s.Service.GetAsync(a.Id))!; await s.Service.ReopenAsync(a.Id, da.Invoice.Version);
        var report = await Reviews(s).PreviewAsync(b.Id, DraftFor(order, "B", quantity: 2), db.Invoice.Version); Assert.Contains(report.Warnings, w => w.Code == "OverQuantity"); Assert.Equal(1m, report.Items[0].PreviouslyApproved);
        da = (await s.Service.GetAsync(a.Id))!; await AcknowledgeAndApprove(s, a.Id, DraftFor(order, "A", quantity: 0.5m), da.Invoice.Version);
        report = await Reviews(s).PreviewAsync(b.Id, DraftFor(order, "B", quantity: 1.5m), db.Invoice.Version); Assert.Empty(report.Warnings); Assert.Equal(0.5m, report.Items[0].PreviouslyApproved);
        da = (await s.Service.GetAsync(a.Id))!; await s.Service.ReopenAsync(a.Id, da.Invoice.Version); da = (await s.Service.GetAsync(a.Id))!;
        await AcknowledgeAndApprove(s, a.Id, DraftFor(number: "A"), da.Invoice.Version);
        report = await Reviews(s).PreviewAsync(b.Id, DraftFor(order, "B", quantity: 2), db.Invoice.Version); Assert.Equal(0m, report.Items[0].PreviouslyApproved); Assert.Empty(report.Warnings);
        Assert.Equal(frozen, (await Reviews(s).SnapshotAsync(a.Id, 1))!.ReportJson); Assert.Equal(csv, await s.Service.ExportAsync(a.Id, 1));
    }

    [Fact]
    public async Task DifferentBytesWithEquivalentIdentityWarnAcrossCurrenciesWithoutCombiningAmounts()
    {
        await using var s = new Store(); await s.Init(); var a = await s.Upload(); var b = await s.Upload("northstar-scan.png", mime: "image/png"); var da = (await s.Service.GetAsync(a.Id))!; var db = (await s.Service.GetAsync(b.Id))!;
        var draft = Draft.From(db.Revision); draft.SupplierName = " NORTHSTAR   STUDIO "; draft.InvoiceNumber = "ＮＳ－２０２６－１０４"; draft.Currency = "EUR";
        var report = await Reviews(s).PreviewAsync(b.Id, draft, db.Invoice.Version); var duplicate = Assert.Single(report.Duplicates); Assert.Equal(a.Id, duplicate.InvoiceId); Assert.Equal("USD", duplicate.Currency); Assert.Equal(330m, duplicate.Total);
        Assert.Contains(report.Warnings, w => w.Code == "BusinessDuplicate"); Assert.Equal("EUR", draft.Currency);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(b.Id, draft, db.Invoice.Version, true));
        await AcknowledgeAndApprove(s, b.Id, draft, db.Invoice.Version); Assert.Equal(330m, (await s.Service.GetAsync(b.Id))!.Revision.Total);
        Assert.Empty((await Reviews(s).PreviewAsync(a.Id, Draft.From(da.Revision), da.Invoice.Version)).Items);
    }

    [Fact]
    public async Task NewlyArrivedDuplicateInvalidatesPriorWarningAcknowledgement()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s, Input(quantity: 1)); var a = await s.Upload(); var da = (await s.Service.GetAsync(a.Id))!; var draft = DraftFor(order, quantity: 2);
        draft.BusinessReviewToken = (await Reviews(s).PreviewAsync(a.Id, draft, da.Invoice.Version)).Token; draft.ExceptionReason = "Additional synthetic quantity accepted.";
        var b = await s.Upload("unknown.pdf"); var db = (await s.Service.GetAsync(b.Id))!; await s.Service.SaveAsync(b.Id, DraftFor(number: "INV 001"), db.Invoice.Version, false);
        var error = await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(a.Id, draft, da.Invoice.Version, true)); Assert.Contains("Run business checks again", error.Message);
        Assert.Empty(await Reviews(s).HistoryAsync(a.Id));
    }

    [Fact]
    public async Task DuplicateHistoryRemainsVisibleAfterOtherInvoiceIsReopenedAndRenamed()
    {
        await using var s = new Store(); await s.Init(); var a = await s.Upload(); var da = (await s.Service.GetAsync(a.Id))!;
        await s.Service.SaveAsync(a.Id, DraftFor(number: "Historical"), da.Invoice.Version, true); da = (await s.Service.GetAsync(a.Id))!; await s.Service.ReopenAsync(a.Id, da.Invoice.Version); da = (await s.Service.GetAsync(a.Id))!;
        await s.Service.SaveAsync(a.Id, DraftFor(number: "Renamed"), da.Invoice.Version, false);
        var b = await s.Upload("unknown.pdf"); var db = (await s.Service.GetAsync(b.Id))!; var report = await Reviews(s).PreviewAsync(b.Id, DraftFor(number: "historical"), db.Invoice.Version);
        Assert.Equal(1, Assert.Single(report.Duplicates).Revision);
    }

    [Fact]
    public async Task OwnerAndWorkspaceChecksProtectTermsMappingsAndSnapshotReads()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s); var a = await s.Upload(); var da = (await s.Service.GetAsync(a.Id))!;
        var op = Orders(s, new(isOwner: false)); Assert.Single(await op.ListAsync()); await Assert.ThrowsAsync<InvoiceException>(() => op.CreateAsync(Input())); await Assert.ThrowsAsync<InvoiceException>(() => op.ToggleAsync(order.Id, order.Version));
        var foreignId = Guid.NewGuid(); await using (var db = s.CreateDbContext()) { db.Workspaces.Add(new() { Id = foreignId, Name = "Other" }); await db.SaveChangesAsync(); }
        var foreign = Orders(s, new(foreignId)); Assert.Empty(await foreign.ListAsync()); Assert.Empty(await foreign.HistoryAsync(order.Id)); await Assert.ThrowsAsync<InvoiceException>(() => foreign.ToggleAsync(order.Id, order.Version));
        var otherOrderId = await foreign.CreateAsync(Input()); var otherOrder = (await foreign.ListAsync()).Single();
        var draft = DraftFor(order); draft.Lines[0].PurchaseOrderLineId = otherOrder.Lines[0].Id;
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(a.Id, draft, da.Invoice.Version, false)); draft.PurchaseOrderId = otherOrderId;
        await Assert.ThrowsAsync<InvoiceException>(() => Reviews(s).PreviewAsync(a.Id, draft, da.Invoice.Version));
        Assert.Empty((await Reviews(s, new(foreignId)).HistoryAsync(a.Id))); await Assert.ThrowsAsync<InvoiceException>(() => Reviews(s, new(foreignId)).PreviewAsync(a.Id, DraftFor(), da.Invoice.Version));
        Assert.Null(await Reviews(s, new(foreignId)).SnapshotAsync(a.Id, 1));
    }

    [Fact]
    public async Task OrderTermsAreImmutableAndStatusChangesAreVersionedAndAudited()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s); var orders = Orders(s);
        await orders.ToggleAsync(order.Id, order.Version); await Assert.ThrowsAsync<InvoiceException>(() => orders.ToggleAsync(order.Id, order.Version));
        Assert.Equal(2, (await orders.HistoryAsync(order.Id)).Count); await using var db = s.CreateDbContext();
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseOrders SET PriceTolerance=100 WHERE Id={order.Id}"));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseOrderLines SET Quantity=100 WHERE Id={order.Lines[0].Id}"));
        var a = await s.Upload(); var da = (await s.Service.GetAsync(a.Id))!; var draft = DraftFor(order);
        Assert.Contains((await Reviews(s).PreviewAsync(a.Id, draft, da.Invoice.Version)).Warnings, w => w.Code == "OrderClosed");
    }

    [Fact]
    public async Task ReusedOrderNumbersAndInvalidPrecisionAreRejectedWithoutPartialOrders()
    {
        await using var s = new Store(); await s.Init(); await Order(s); var input = Input(); input.Number = "po / 001";
        await Assert.ThrowsAsync<InvoiceException>(() => Orders(s).CreateAsync(input)); input.Number = "New"; input.QuantityTolerance = 0.00001m;
        await Assert.ThrowsAsync<InvoiceException>(() => Orders(s).CreateAsync(input)); input.QuantityTolerance = 0; input.Lines[0].Quantity = 0;
        await Assert.ThrowsAsync<InvoiceException>(() => Orders(s).CreateAsync(input)); Assert.Single(await Orders(s).ListAsync());
    }

    [Fact]
    public async Task ReviewDownloadIsAuthenticatedWorkspaceScopedAndUncacheable()
    {
        await using var app = new SecurityApp(); using var anonymous = app.Browser();
        var id = await app.AsUser(SecurityApp.Owner, async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>(); var invoice = (await service.ListAsync()).Single(i => i.Revisions.Any(r => r.SupplierName == "Northstar Studio"));
            var d = (await service.GetAsync(invoice.Id))!; await service.SaveAsync(invoice.Id, Draft.From(d.Revision), d.Invoice.Version, true); return invoice.Id;
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/business-reviews/{id}/1")).StatusCode);
        using var owner = app.Browser(); await SecurityApp.Login(owner); var response = await owner.GetAsync($"/business-reviews/{id}/1"); Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); Assert.Equal(1, json.RootElement.GetProperty("revision").GetInt32()); Assert.Equal(JsonValueKind.Array, json.RootElement.GetProperty("report").GetProperty("warnings").ValueKind);
        await app.AddUser("other@invoicedesk.example", Guid.NewGuid(), "Operator"); using var other = app.Browser(); await SecurityApp.Login(other, "other@invoicedesk.example"); Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/business-reviews/{id}/1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/business-reviews/{id}/999")).StatusCode);
    }
    [Fact]
    public async Task MigrationPreservesLegacyApprovalsCsvAndOutboxWithoutInventingHistoricalChecks()
    {
        await using var s = new Store(); var invoiceId = Guid.NewGuid(); var revisionId = Guid.NewGuid(); var destinationId = Guid.NewGuid(); var deliveryId = Guid.NewGuid();
        var now = DateTime.UtcNow; var body = "{\"synthetic\":\"legacy approved snapshot\"}"; var hash = InvoiceDesk.Features.Delivery.WebhookProtocol.Hash(body);
        await using (var db = s.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261203235717_SignedDeliveryOutbox");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Invoices (Id,FileHash,StoredKey,OriginalName,ReceivedUtc,ExtractionState,ExtractionKind,PageCount,PixelWidth,PixelHeight,CurrentRevision,Version) VALUES ({invoiceId},'legacy-hash','','legacy.pdf',{now},'NeedsReview','Manual entry',1,0,0,1,'legacy-version')");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Revisions (Id,InvoiceId,Number,State,SupplierName,SupplierEmail,InvoiceNumber,InvoiceDate,Currency,Subtotal,Tax,Discount,Total,ApprovedUtc) VALUES ({revisionId},{invoiceId},1,'Approved','Fictional Legacy','','LEGACY-01','2026-10-01','USD',1000,0,0,1000,{now})");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Lines (Id,RevisionId,Position,Description,Quantity,UnitPrice,LineTotal) VALUES ({Guid.NewGuid()},{revisionId},0,'Legacy service',10000,100000,1000)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Exports (Id,RevisionId,Content,CreatedUtc) VALUES ({Guid.NewGuid()},{revisionId},'legacy csv bytes',{now})");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Destinations (Id,WorkspaceId,Name,Url,KeyName,Enabled,Version) VALUES ({destinationId},{Workspace.LegacyId},'Legacy','https://hooks.example/invoices','legacy',1,'legacy')");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Deliveries (Id,InvoiceId,RevisionId,DestinationId,DestinationUrl,KeyName,PayloadJson,PayloadHash,State,Attempts,CreatedUtc,NextAttemptUtc,LeaseToken,ErrorCode) VALUES ({deliveryId},{invoiceId},{revisionId},{destinationId},'https://hooks.example/invoices','legacy',{body},{hash},'Delivered',1,{now},{now},'legacy','')");
            await db.Database.MigrateAsync();
        }
        var detail = (await s.Service.GetAsync(invoiceId))!; Assert.Equal(10m, detail.Revision.Total); Assert.Null(detail.Revision.PurchaseOrderId); Assert.Null(detail.Revision.Lines[0].PurchaseOrderLineId);
        Assert.Empty(await Reviews(s).HistoryAsync(invoiceId)); Assert.Equal("legacy csv bytes", await s.Service.ExportAsync(invoiceId, 1));
        await using var current = s.CreateDbContext(); var delivery = await current.Deliveries.SingleAsync(d => d.Id == deliveryId); Assert.Equal(body, delivery.PayloadJson); Assert.Equal(hash, delivery.PayloadHash);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => current.Database.ExecuteSqlInterpolatedAsync($"UPDATE Deliveries SET PayloadJson='changed' WHERE Id={deliveryId}"));
    }
    [Fact]
    public async Task SeedPreservesClosedOrderTermsAndHistoryAcrossRestarts()
    {
        await using var s = new Store(); await s.Init(); var seeder = new DemoSeeder(s, s.Extractor, s.Paths, s.Queue, TimeProvider.System, new ExtractionOptions());
        await seeder.SeedAsync(Workspace.LegacyId); var order = Assert.Single(await Orders(s).ListAsync()); Assert.Equal(2, order.Lines.Count);
        await Orders(s).ToggleAsync(order.Id, order.Version); await seeder.SeedAsync(Workspace.LegacyId);
        var unchanged = Assert.Single(await Orders(s).ListAsync()); Assert.True(unchanged.Closed); Assert.Equal(order.Id, unchanged.Id); Assert.Equal(2, (await Orders(s).HistoryAsync(order.Id)).Count);
    }
    [Fact]
    public async Task MatchingIdentityInAnotherWorkspaceNeverCreatesADuplicateWarning()
    {
        await using var s = new Store(); await s.Init(); var workspace = Guid.NewGuid(); await using (var db = s.CreateDbContext()) { db.Workspaces.Add(new() { Id = workspace, Name = "Other" }); await db.SaveChangesAsync(); }
        var other = new InvoiceService(s, s.Paths, TimeProvider.System, new(), new TestAccess(workspace));
        await using var file = File.OpenRead(Path.Combine(s.Paths.Samples, "unknown.pdf")); var received = await other.UploadAsync(file, "unknown.pdf", "application/pdf"); await s.Queue.RunOneAsync(received.Id);
        var od = (await other.GetAsync(received.Id))!; await other.SaveAsync(received.Id, DraftFor(), od.Invoice.Version, false);
        var local = await s.Upload(); var ld = (await s.Service.GetAsync(local.Id))!;
        Assert.Empty((await Reviews(s).PreviewAsync(local.Id, DraftFor(), ld.Invoice.Version)).Duplicates);
    }

    [Fact]
    public async Task ReviewMetadataDoesNotLeakIntoTheExistingWebhookContract()
    {
        await using var s = new Store(); await s.Init(); var order = await Order(s, Input(quantity: 1)); var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!;
        await AcknowledgeAndApprove(s, upload.Id, DraftFor(order, quantity: 2), d.Invoice.Version, "Internal synthetic exception justification.");
        var approved = (await s.Service.GetAsync(upload.Id))!; Assert.NotNull(approved.Revision.PurchaseOrderId);
        var id = Guid.NewGuid(); var payload = InvoiceDesk.Features.Delivery.WebhookProtocol.Payload(id, approved.Invoice, approved.Revision);
        Assert.DoesNotContain("purchaseOrder", payload, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("exceptionReason", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Internal synthetic", payload); Assert.DoesNotContain("businessReviewToken", payload, StringComparison.OrdinalIgnoreCase);
        Assert.True(InvoiceDesk.Features.Delivery.WebhookProtocol.IsValidPayload(payload, id));
    }

}
