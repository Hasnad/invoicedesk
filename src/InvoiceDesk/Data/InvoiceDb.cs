using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InvoiceDesk.Data;

public class InvoiceDb(DbContextOptions<InvoiceDb> options) : DbContext(options)
{
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceRevision> Revisions => Set<InvoiceRevision>();
    public DbSet<InvoiceLine> Lines => Set<InvoiceLine>();
    public DbSet<ActivityEvent> Activity => Set<ActivityEvent>();
    public DbSet<CsvSnapshot> Exports => Set<CsvSnapshot>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        var cents = new ValueConverter<decimal, long>(v => Money.ToInteger(v, 100), v => v / 100m);
        var units = new ValueConverter<decimal, long>(v => Money.ToInteger(v, 10000), v => v / 10000m);
        b.Entity<Invoice>().HasIndex(x => x.FileHash).IsUnique();
        b.Entity<Invoice>().Property(x => x.Version).IsConcurrencyToken();
        b.Entity<Invoice>().HasMany(x => x.Revisions).WithOne().HasForeignKey(x => x.InvoiceId);
        b.Entity<InvoiceRevision>().HasIndex(x => new { x.InvoiceId, x.Number }).IsUnique();
        b.Entity<InvoiceRevision>().HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.RevisionId);
        foreach (var name in new[] { "Subtotal", "Tax", "Discount", "Total" })
            b.Entity<InvoiceRevision>().Property<decimal>(name).HasConversion(cents).HasColumnType("INTEGER");
        b.Entity<InvoiceLine>().Property(x => x.Quantity).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<InvoiceLine>().Property(x => x.UnitPrice).HasConversion(units).HasColumnType("INTEGER");
        b.Entity<InvoiceLine>().Property(x => x.LineTotal).HasConversion(cents).HasColumnType("INTEGER");
        b.Entity<ActivityEvent>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        b.Entity<CsvSnapshot>().HasIndex(x => x.RevisionId).IsUnique();
        b.Entity<CsvSnapshot>().HasOne<InvoiceRevision>().WithMany().HasForeignKey(x => x.RevisionId);
    }
}
