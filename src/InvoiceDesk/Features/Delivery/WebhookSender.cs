using System.Globalization;
using InvoiceDesk.Features.PublicDemo;
using System.Net;
using System.Text;
using System.Text.Json;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Invoices;

namespace InvoiceDesk.Features.Delivery;

public record DeliveryResult(bool Success, bool Transient, string Code, int? StatusCode = null, TimeSpan? RetryAfter = null);
public interface IWebhookSender { Task<DeliveryResult> SendAsync(ExportDelivery delivery, CancellationToken ct); }
public sealed class WebhookSender(HttpClient client, DestinationPolicy policy, WebhookOptions options, TimeProvider clock, DemoOptions? demo = null) : IWebhookSender
{
    public async Task<DeliveryResult> SendAsync(ExportDelivery delivery, CancellationToken ct)
    {
        if (demo?.Enabled == true) return new(false, false, "DemoRestricted");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var uri = policy.Validate(delivery.DestinationUrl);
            await policy.ResolveAsync(uri, deadline.Token);
            if (!options.HasKey(delivery.KeyName)) return new(false, false, "SigningKeyUnavailable");
            if (WebhookProtocol.Hash(delivery.PayloadJson) != delivery.PayloadHash) return new(false, false, "SnapshotInvalid");
            var timestamp = clock.GetUtcNow().ToUnixTimeSeconds();
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(delivery.PayloadJson, Encoding.UTF8, "application/json") };
            request.Headers.Add("Idempotency-Key", delivery.Id.ToString("D"));
            request.Headers.Add("X-InvoiceDesk-Delivery", delivery.Id.ToString("D"));
            request.Headers.Add("X-InvoiceDesk-Key-Id", delivery.KeyName);
            request.Headers.Add("X-InvoiceDesk-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add("X-InvoiceDesk-Signature", WebhookProtocol.Sign(options.SigningKeys[delivery.KeyName], delivery.KeyName, timestamp, delivery.Id, delivery.PayloadHash));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var transient = status is 408 or 429 || status >= 500;
                var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - clock.GetUtcNow());
                if (retry is not null) retry = TimeSpan.FromSeconds(Math.Clamp(retry.Value.TotalSeconds, 1, 300));
                return new(false, transient, status is >= 300 and < 400 ? "RedirectRejected" : transient ? "ReceiverUnavailable" : "ReceiverRejected", status, transient ? retry : null);
            }
            if (response.Content.Headers.ContentLength > 16 * 1024) return new(false, true, "InvalidAcknowledgement", status);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var payload = await BoundedReadAsync(stream, 16 * 1024, deadline.Token);
            if (!Acknowledged(payload, delivery.Id, delivery.PayloadHash)) return new(false, true, "InvalidAcknowledgement", status);
            return new(true, false, "Acknowledged", status);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(false, true, "Timeout"); }
        catch (HttpRequestException ex) when (Blocked(ex)) { return new(false, false, "DestinationBlocked"); }
        catch (InvoiceException) { return new(false, false, "DestinationBlocked"); }
        catch (System.Text.DecoderFallbackException) { return new(false, true, "InvalidAcknowledgement"); }
        catch (JsonException) { return new(false, true, "InvalidAcknowledgement"); }
        catch (InvalidOperationException) { return new(false, true, "InvalidAcknowledgement"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException) { return new(false, true, "TransportUnavailable"); }
    }
    private static bool Blocked(Exception? error) => error is not null && (error is InvoiceException || Blocked(error.InnerException));
    public static async Task<string> BoundedReadAsync(Stream source, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream(); var chunk = new byte[8192]; int read;
        while ((read = await source.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + read > limit) throw new JsonException("Bounded payload exceeded.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        return new UTF8Encoding(false, true).GetString(buffer.ToArray());
    }
    private static bool Acknowledged(string json, Guid id, string hash)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        var root = document.RootElement;
        return root.TryGetProperty("accepted", out var accepted) && accepted.ValueKind == JsonValueKind.True &&
            root.TryGetProperty("deliveryId", out var key) && key.TryGetGuid(out var delivered) && delivered == id &&
            root.TryGetProperty("payloadHash", out var bodyHash) && bodyHash.GetString() == hash;
    }
}
