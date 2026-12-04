using Microsoft.AspNetCore.Identity;

namespace InvoiceDesk.Data;

public class Workspace
{
    public static readonly Guid LegacyId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
}
public class AppUser : IdentityUser
{
    public Guid WorkspaceId { get; set; }
    public bool Enabled { get; set; } = true;
}

public class Invoice
{
    public Guid WorkspaceId { get; set; } = Workspace.LegacyId;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileHash { get; set; } = "";
    public string StoredKey { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public DateTime ReceivedUtc { get; set; } = DateTime.UtcNow;
    public string ExtractionState { get; set; } = "NeedsReview";
    public string ExtractionKind { get; set; } = "Manual entry";
    public string ContentType { get; set; } = "application/pdf";
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
    public int PageCount { get; set; }
    public int CurrentRevision { get; set; } = 1;
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
    public List<InvoiceRevision> Revisions { get; set; } = [];
}

public class InvoiceRevision
{
    public Guid? PurchaseOrderId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public int Number { get; set; } = 1;
    public string State { get; set; } = "Draft";
    public string SupplierName { get; set; } = "";
    public string SupplierEmail { get; set; } = "";
    public string InvoiceNumber { get; set; } = "";
    public DateOnly? InvoiceDate { get; set; }
    public DateOnly? DueDate { get; set; }
    public string Currency { get; set; } = "";
    public decimal? Subtotal { get; set; }
    public decimal? Tax { get; set; }
    public decimal? Discount { get; set; }
    public decimal? Total { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public List<InvoiceLine> Lines { get; set; } = [];
}

public class InvoiceLine
{
    public Guid? PurchaseOrderLineId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RevisionId { get; set; }
    public int Position { get; set; }
    public string Description { get; set; } = "";
    public decimal? Quantity { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal? LineTotal { get; set; }
}

public class ActivityEvent
{
    public long Id { get; set; }
    public Guid InvoiceId { get; set; }
    public int Revision { get; set; }
    public string Actor { get; set; } = "Local operator";
    public string Action { get; set; } = "";
    public string Result { get; set; } = "";
    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;
}

public class CsvSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RevisionId { get; set; }
    public string Content { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class ExtractionJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public Guid RevisionId { get; set; }
    public string ProviderKind { get; set; } = "Demo fixture";
    public string Model { get; set; } = "";
    public string State { get; set; } = "Queued";
    public int Attempts { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public string LeaseToken { get; set; } = "";
    public DateTime? LeaseExpiresUtc { get; set; }
    public string ExpectedVersion { get; set; } = "";
    public string ErrorCode { get; set; } = "";
}

public class ExtractionAttempt
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public string LeaseToken { get; set; } = "";
    public string ProviderKind { get; set; } = "Demo fixture";
    public string SchemaVersion { get; set; } = "invoice-v1";
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public string ResultCode { get; set; } = "Processing";
}

public class WebhookDestination
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string KeyName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
}
public class ExportDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid DestinationId { get; set; }
    public string DestinationUrl { get; set; } = "";
    public string KeyName { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string State { get; set; } = "Queued";
    public int Attempts { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public DateTime? DeliveredUtc { get; set; }
    public string LeaseToken { get; set; } = "";
    public DateTime? LeaseExpiresUtc { get; set; }
    public string ErrorCode { get; set; } = "";
}
public class DeliveryAttempt
{
    public long Id { get; set; }
    public Guid DeliveryId { get; set; }
    public string LeaseToken { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public string ResultCode { get; set; } = "Processing";
    public int? StatusCode { get; set; }
}

public class PurchaseOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public string Number { get; set; } = "";
    public string NumberKey { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Currency { get; set; } = "";
    public decimal QuantityTolerance { get; set; }
    public decimal PriceTolerance { get; set; }
    public bool Closed { get; set; }
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public List<PurchaseOrderLine> Lines { get; set; } = [];
}
public class PurchaseOrderLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PurchaseOrderId { get; set; }
    public int Position { get; set; }
    public string ItemCode { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}
public class PurchaseOrderEvent
{
    public long Id { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public DateTime OccurredUtc { get; set; }
}
public class BusinessReviewSnapshot
{
    public Guid RevisionId { get; set; }
    public string ReportJson { get; set; } = "";
    public string ExceptionReason { get; set; } = "";
    public string ReviewedBy { get; set; } = "";
    public DateTime ReviewedUtc { get; set; }
}

public class DemoSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public bool Ready { get; set; }
    public int ResetCount { get; set; }
    public int MutationCount { get; set; }
}
