using System.Globalization;
using InvoiceDesk.Data;

namespace InvoiceDesk.Features.Exports;

public static class CsvWriter
{
    public static string Text(string value)
    {
        // Prefix the original value, not a trimmed copy, to preserve content while neutralizing formulas.
        var offset = 0;
        var unsafePrefix = false;
        while (offset < value.Length && (char.IsWhiteSpace(value[offset]) || value[offset] == '\ufeff'))
        {
            unsafePrefix |= value[offset] is '\t' or '\r' or '\n';
            offset++;
        }
        unsafePrefix |= offset < value.Length && "=+-@".Contains(value[offset]);
        if (unsafePrefix)
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
    public static string Build(InvoiceRevision r)
    {
        static string N(decimal? x, string format = "0.00") => (x ?? throw new InvalidOperationException("Approved values cannot be missing.")).ToString(format, CultureInfo.InvariantCulture);
        var rows = new List<string> { "revision,supplier,supplier_email,invoice_number,invoice_date,due_date,currency,description,quantity,unit_price,line_total,subtotal,tax,discount,total" };
        foreach (var line in r.Lines.OrderBy(x => x.Position))
            rows.Add(string.Join(",", r.Number.ToString(CultureInfo.InvariantCulture), Text(r.SupplierName), Text(r.SupplierEmail),
                Text(r.InvoiceNumber), r.InvoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Text(r.Currency), Text(line.Description),
                N(line.Quantity, "0.####"), N(line.UnitPrice, "0.####"), N(line.LineTotal), N(r.Subtotal), N(r.Tax), N(r.Discount), N(r.Total)));
        return string.Join("\r\n", rows) + "\r\n";
    }
}
