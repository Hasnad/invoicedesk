using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InvoiceDesk.Data;

public class InvoiceDb(DbContextOptions<InvoiceDb> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<DemoSession> DemoSessions => Set<DemoSession>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<PurchaseOrderEvent> PurchaseOrderEvents => Set<PurchaseOrderEvent>();
    public DbSet<BusinessReviewSnapshot> BusinessReviews => Set<BusinessReviewSnapshot>();
    public DbSet<WebhookDestination> Destinations => Set<WebhookDestination>();
    public DbSet<ExportDelivery> Deliveries => Set<ExportDelivery>();
    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceRevision> Revisions => Set<InvoiceRevision>();
    public DbSet<InvoiceLine> Lines => Set<InvoiceLine>();
    public DbSet<ActivityEvent> Activity => Set<ActivityEvent>();
    public DbSet<CsvSnapshot> Exports => Set<CsvSnapshot>();

    public DbSet<ExtractionJob> Jobs => Set<ExtractionJob>();
    public DbSet<ExtractionAttempt> Attempts => Set<ExtractionAttempt>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<DemoSession>().HasOne<Workspace>().WithMany().HasForeignKey(s => s.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<DemoSession>().HasIndex(s => s.WorkspaceId).IsUnique();
        b.Entity<DemoSession>().HasIndex(s => s.ExpiresUtc);
        b.Entity<WebhookDestination>().HasOne<Workspace>().WithMany().HasForeignKey(d => d.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<WebhookDestination>().Property(d => d.Version).IsConcurrencyToken();
        b.Entity<ExportDelivery>().HasOne<Invoice>().WithMany().HasForeignKey(d => d.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ExportDelivery>().HasOne<InvoiceRevision>().WithMany().HasForeignKey(d => d.RevisionId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ExportDelivery>().HasOne<WebhookDestination>().WithMany().HasForeignKey(d => d.DestinationId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ExportDelivery>().HasIndex(d => new { d.RevisionId, d.DestinationId }).IsUnique();
        b.Entity<ExportDelivery>().HasIndex(d => new { d.State, d.NextAttemptUtc });
        b.Entity<DeliveryAttempt>().HasOne<ExportDelivery>().WithMany().HasForeignKey(a => a.DeliveryId);
        b.Entity<DeliveryAttempt>().HasIndex(a => new { a.DeliveryId, a.LeaseToken }).IsUnique();
        b.Entity<Workspace>().Property(w => w.Name).HasMaxLength(100);
        b.Entity<Workspace>().HasData(new Workspace { Id = Workspace.LegacyId, Name = "Local workspace" });
        b.Entity<AppUser>().HasOne<Workspace>().WithMany().HasForeignKey(u => u.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Invoice>().Property(i => i.WorkspaceId).HasDefaultValue(Workspace.LegacyId);
        b.Entity<Invoice>().HasOne<Workspace>().WithMany().HasForeignKey(i => i.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Invoice>().Property(x => x.ContentType).HasDefaultValue("application/pdf");
        b.Entity<ExtractionJob>().Property(x => x.ProviderKind).HasDefaultValue("Demo fixture");
        b.Entity<ExtractionAttempt>().Property(x => x.SchemaVersion).HasDefaultValue("invoice-v1");
        b.Entity<ExtractionJob>().HasIndex(x => x.InvoiceId).IsUnique();
        b.Entity<ExtractionJob>().HasIndex(x => new { x.State, x.NextAttemptUtc });
        b.Entity<ExtractionJob>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        b.Entity<ExtractionJob>().HasOne<InvoiceRevision>().WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ExtractionAttempt>().HasOne<ExtractionJob>().WithMany().HasForeignKey(x => x.JobId);
        b.Entity<ExtractionAttempt>().HasIndex(x => new { x.JobId, x.LeaseToken }).IsUnique();
        var cents = new ValueConverter<decimal, long>(v => Money.ToInteger(v, 100), v => v / 100m);
        var units = new ValueConverter<decimal, long>(v => Money.ToInteger(v, 10000), v => v / 10000m);
        b.Entity<PurchaseOrder>().HasOne<Workspace>().WithMany().HasForeignKey(p => p.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PurchaseOrder>().HasIndex(p => new { p.WorkspaceId, p.NumberKey }).IsUnique();
        b.Entity<PurchaseOrder>().Property(p => p.Version).IsConcurrencyToken();
        b.Entity<PurchaseOrder>().Property(p => p.QuantityTolerance).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<PurchaseOrder>().Property(p => p.PriceTolerance).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<PurchaseOrder>().HasMany(p => p.Lines).WithOne().HasForeignKey(l => l.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PurchaseOrderLine>().Property(l => l.Quantity).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<PurchaseOrderLine>().Property(l => l.UnitPrice).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<PurchaseOrderEvent>().HasOne<PurchaseOrder>().WithMany().HasForeignKey(e => e.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InvoiceRevision>().HasOne<PurchaseOrder>().WithMany().HasForeignKey(r => r.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InvoiceLine>().HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(l => l.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BusinessReviewSnapshot>().HasKey(s => s.RevisionId);
        b.Entity<BusinessReviewSnapshot>().HasOne<InvoiceRevision>().WithOne().HasForeignKey<BusinessReviewSnapshot>(s => s.RevisionId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Invoice>().HasIndex(x => new { x.WorkspaceId, x.FileHash }).IsUnique();
        b.Entity<Invoice>().Property(x => x.Version).IsConcurrencyToken();
        b.Entity<Invoice>().HasMany(x => x.Revisions).WithOne().HasForeignKey(x => x.InvoiceId);
        b.Entity<InvoiceRevision>().HasIndex(x => new { x.InvoiceId, x.Number }).IsUnique();
        b.Entity<InvoiceRevision>().HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.RevisionId);
        foreach (var name in new[] { "Subtotal", "Tax", "Discount", "Total" })
            b.Entity<InvoiceRevision>().Property<decimal?>(name).HasConversion(cents).HasColumnType("INTEGER");
        b.Entity<InvoiceLine>().Property(x => x.Quantity).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<InvoiceLine>().Property(x => x.UnitPrice).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<InvoiceLine>().Property(x => x.LineTotal).HasConversion(cents).HasColumnType("INTEGER");
        b.Entity<ActivityEvent>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        b.Entity<CsvSnapshot>().HasIndex(x => x.RevisionId).IsUnique();
        b.Entity<CsvSnapshot>().HasOne<InvoiceRevision>().WithMany().HasForeignKey(x => x.RevisionId);
    }
}
