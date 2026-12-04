using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Invoices;

namespace InvoiceDesk.Features.Delivery;

public static class WebhookProtocol
{
    public const int MaxPayloadBytes = 512 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 16, AllowDuplicateProperties = false };
    public static string Hash(string payload) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    public static string Sign(string key, string keyId, long timestamp, Guid id, string hash) => "v1=" + Convert.ToHexStringLower(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes($"v1\n{keyId}\n{timestamp.ToString(CultureInfo.InvariantCulture)}\n{id:D}\n{hash}")));
    public static bool Verify(WebhookOptions keys, string keyId, string timestamp, string id, string signature, string payload, DateTimeOffset now)
    {
        if (!keys.HasKey(keyId) || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || !Guid.TryParseExact(id, "D", out var deliveryId) ||
            timestamp != seconds.ToString(CultureInfo.InvariantCulture) || seconds < now.ToUnixTimeSeconds() - 300 || seconds > now.ToUnixTimeSeconds() + 300 || signature.Length != 67) return false;
        var expected = Sign(keys.SigningKeys[keyId], keyId, seconds, deliveryId, Hash(payload));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }
    public static string Payload(Guid deliveryId, Invoice invoice, InvoiceRevision revision) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, deliveryId, workspaceId = invoice.WorkspaceId, invoiceId = invoice.Id, revisionId = revision.Id,
        revision = revision.Number, approvedUtc = revision.ApprovedUtc is DateTime approved ? DateTime.SpecifyKind(approved, DateTimeKind.Utc) : (DateTime?)null,
        invoice = Draft.From(revision)
    }, Json);
    private static bool ValidDraft(Draft d)
    {
        if (d.SupplierName is null || d.SupplierEmail is null || d.InvoiceNumber is null || d.Currency is null || d.Lines is null || d.Lines.Any(l => l is null || l.Description is null)) return false;
        Money.RequireStorable(d); return Money.Validate(d).Count == 0;
    }
    public static bool IsValidPayload(string payload, Guid id)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes) return false;
            using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            return root.GetProperty("schemaVersion").GetInt32() == 1 && root.GetProperty("deliveryId").GetGuid() == id &&
                root.GetProperty("workspaceId").GetGuid() != Guid.Empty && root.GetProperty("invoiceId").GetGuid() != Guid.Empty &&
                root.GetProperty("revisionId").GetGuid() != Guid.Empty && root.GetProperty("revision").GetInt32() > 0 &&
                root.GetProperty("approvedUtc").GetDateTime().Kind == DateTimeKind.Utc &&
                JsonSerializer.Deserialize<Draft>(root.GetProperty("invoice"), Json) is Draft draft && ValidDraft(draft);
        }
        catch (Exception ex) when (ex is InvoiceException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException) { return false; }
    }
}
