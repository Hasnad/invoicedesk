using InvoiceDesk.Data;
using System.Text.Json.Serialization;

namespace InvoiceDesk.Features.Invoices;

public class Draft
{
    // Review metadata is never accepted from extraction or added to the v1 webhook payload.
    [JsonIgnore] public Guid? PurchaseOrderId { get; set; }
    [JsonIgnore] public string BusinessReviewToken { get; set; } = "";
    [JsonIgnore] public string ExceptionReason { get; set; } = "";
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
    public List<DraftLine> Lines { get; set; } = [];

    public static Draft From(InvoiceRevision r) => new()
    {
        PurchaseOrderId = r.PurchaseOrderId,
        SupplierName = r.SupplierName,
        SupplierEmail = r.SupplierEmail,
        InvoiceNumber = r.InvoiceNumber,
        InvoiceDate = r.InvoiceDate,
        DueDate = r.DueDate,
        Currency = r.Currency,
        Subtotal = r.Subtotal,
        Tax = r.Tax,
        Discount = r.Discount,
        Total = r.Total,
        Lines = r.Lines.OrderBy(x => x.Position).Select(x => new DraftLine
        { PurchaseOrderLineId = x.PurchaseOrderLineId, Description = x.Description, Quantity = x.Quantity, UnitPrice = x.UnitPrice, LineTotal = x.LineTotal }).ToList()
    };

    public void Apply(InvoiceRevision r)
    {
        r.PurchaseOrderId = PurchaseOrderId;
        r.SupplierName = SupplierName.Trim(); r.SupplierEmail = SupplierEmail.Trim();
        r.InvoiceNumber = InvoiceNumber.Trim(); r.InvoiceDate = InvoiceDate; r.DueDate = DueDate;
        r.Currency = Currency.Trim().ToUpperInvariant(); r.Subtotal = Subtotal;
        r.Tax = Tax; r.Discount = Discount; r.Total = Total;
        r.Lines.Clear();
        r.Lines = Lines.Select((l, i) => new InvoiceLine
        {
            PurchaseOrderLineId = l.PurchaseOrderLineId,
            RevisionId = r.Id,
            Position = i,
            Description = l.Description.Trim(),
            Quantity = l.Quantity,
            UnitPrice = l.UnitPrice,
            LineTotal = l.LineTotal
        }).ToList();
    }
}

public class DraftLine
{
    [JsonIgnore] public Guid? PurchaseOrderLineId { get; set; }
    public string Description { get; set; } = "";
    public decimal? Quantity { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal? LineTotal { get; set; }
}

public record Issue(string Field, string Message);
public class InvoiceException(string message) : Exception(message);

public static class Money
{
    public static readonly string[] Currencies = ["BDT", "USD", "EUR", "GBP"];
    public const decimal MaxAmount = 1_000_000_000m;
    public static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
    public static long ToInteger(decimal value, int scale)
    {
        var scaled = checked(value * scale);
        if (scaled != decimal.Truncate(scaled)) throw new InvoiceException("Amount has unsupported decimal precision.");
        return checked((long)scaled);
    }
    public static bool Fits(decimal? value, int scale, decimal max = MaxAmount) =>
        value is decimal v && v >= 0 && v <= max && decimal.Truncate(v * scale) == v * scale;

    public static List<Issue> Validate(Draft d)
    {
        List<Issue> issues = [];
        void Add(string f, string m) => issues.Add(new(f, m));
        if (string.IsNullOrWhiteSpace(d.SupplierName)) Add("SupplierName", "Supplier name is required.");
        if (d.SupplierName.Length > 200) Add("SupplierName", "Use 200 characters or fewer.");
        if (d.SupplierEmail.Length > 254 || (d.SupplierEmail.Length > 0 && !System.Net.Mail.MailAddress.TryCreate(d.SupplierEmail, out _)))
            Add("SupplierEmail", "Enter a valid email address or leave it empty.");
        if (string.IsNullOrWhiteSpace(d.InvoiceNumber)) Add("InvoiceNumber", "Invoice number is required.");
        if (d.InvoiceNumber.Length > 100) Add("InvoiceNumber", "Use 100 characters or fewer.");
        if (d.InvoiceDate is null) Add("InvoiceDate", "Invoice date is required.");
        if (d.DueDate < d.InvoiceDate) Add("DueDate", "Due date cannot precede the invoice date.");
        if (!Currencies.Contains(d.Currency.Trim().ToUpperInvariant())) Add("Currency", "Choose BDT, USD, EUR, or GBP.");
        if (d.Lines.Count is < 1 or > 100) Add("Lines", "An invoice needs 1–100 line items.");
        bool arithmeticSafe = true;
        for (var i = 0; i < d.Lines.Count; i++)
        {
            var l = d.Lines[i];
            if (string.IsNullOrWhiteSpace(l.Description) || l.Description.Length > 500) Add($"Lines[{i}].Description", "Use a description of 1–500 characters.");
            if (l.Quantity <= 0 || !Fits(l.Quantity, 10000, 1_000_000m))
            { Add($"Lines[{i}].Quantity", "Quantity must be positive, at most 1,000,000, with up to 4 decimals."); arithmeticSafe = false; }
            if (!Fits(l.UnitPrice, 10000))
            { Add($"Lines[{i}].UnitPrice", "Use a nonnegative unit price up to 1 billion, with up to 4 decimals."); arithmeticSafe = false; }
            if (!Fits(l.LineTotal, 100)) Add($"Lines[{i}].LineTotal", "Use a nonnegative line total up to 1 billion, with up to 2 decimals.");
            if (Fits(l.Quantity, 10000, 1_000_000m) && Fits(l.UnitPrice, 10000))
            {
                var expected = Round(checked(l.Quantity!.Value * l.UnitPrice!.Value));
                if (expected > MaxAmount || l.LineTotal != expected) Add($"Lines[{i}].LineTotal", $"Quantity × price should be {expected:0.00}.");
            }
        }
        foreach (var (name, value) in new[] { ("Subtotal", d.Subtotal), ("Tax", d.Tax), ("Discount", d.Discount), ("Total", d.Total) })
            if (!Fits(value, 100)) Add(name, "Use a nonnegative amount up to 1 billion, with up to 2 decimals. Credit notes are not supported.");
        if (arithmeticSafe && d.Lines.Count <= 100)
        {
            var subtotal = d.Lines.Sum(x => Round(checked(x.Quantity!.Value * x.UnitPrice!.Value)));
            if (d.Subtotal != subtotal) Add("Subtotal", $"Rounded line totals should sum to {subtotal:0.00}.");
        }
        // Bound checks above make addition safe even for malformed drafts.
        if (Fits(d.Subtotal, 100) && Fits(d.Tax, 100) && Fits(d.Discount, 100))
        {
            var total = d.Subtotal!.Value + d.Tax!.Value - d.Discount!.Value;
            if (d.Total != total || total < 0 || total > MaxAmount) Add("Total", $"Subtotal + tax − discount should be {total:0.00}.");
        }
        return issues;
    }

    public static void RequireStorable(Draft d)
    {
        if (d.Lines.Count > 100 || d.SupplierName.Length > 200 || d.SupplierEmail.Length > 254 || d.InvoiceNumber.Length > 100 ||
            d.Currency.Length > 10 || d.Lines.Any(l => l.Description.Length > 500))
            throw new InvoiceException("The draft exceeds the field or 100-line limit.");
        if (new[] { d.Subtotal, d.Tax, d.Discount, d.Total }.Any(x => x is not null && !Fits(x, 100)) ||
            d.Lines.Any(x => (x.Quantity is not null && !Fits(x.Quantity, 10000, 1_000_000m)) || (x.UnitPrice is not null && !Fits(x.UnitPrice, 10000)) || (x.LineTotal is not null && !Fits(x.LineTotal, 100))))
            throw new InvoiceException("Draft not saved: use nonnegative amounts within the documented limits; totals allow 2 decimals and quantity/unit price allow 4.");
    }
}
