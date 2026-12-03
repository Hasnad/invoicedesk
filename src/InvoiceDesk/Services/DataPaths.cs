namespace InvoiceDesk.Services;

public record DataPaths(string Root, string Samples)
{
    public string Documents => Path.Combine(Root, "documents");
    public string Database => Path.Combine(Root, "invoicedesk.db");
}
