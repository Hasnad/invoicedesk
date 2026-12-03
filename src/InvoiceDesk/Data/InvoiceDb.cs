using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InvoiceDesk.Data;

public class InvoiceDb(DbContextOptions<InvoiceDb> options) : IdentityDbContext<AppUser>(options)
{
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
