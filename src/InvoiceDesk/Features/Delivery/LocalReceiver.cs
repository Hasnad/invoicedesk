using System.Text.Json;

namespace InvoiceDesk.Features.Delivery;

// Development-only HMAC verification boundary in front of the synthetic n8n workflow.
// No invoice UI, Identity bootstrap, arbitrary URL or public diagnostics are exposed here.
public static class LocalReceiver
{
    public static async Task RunAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args.Where(a => a != "--receiver").ToArray());
        if (builder.Configuration.GetValue<bool>("InvoiceDesk:Demo:Enabled")) throw new InvalidOperationException("Public demo cannot start an integration receiver.");
        if (!builder.Environment.IsDevelopment()) throw new InvalidOperationException("The sample receiver requires Development environment.");
        var options = builder.Configuration.GetSection("InvoiceDesk:Webhooks").Get<WebhookOptions>() ?? new();
        var token = builder.Configuration["InvoiceDesk:ReceiverToken"] ?? "";
        if (!options.HasKey("localn8n") || token.Length < 32) throw new InvalidOperationException("Configure generated local receiver signing and authentication keys.");
        builder.Services.AddSingleton(options); builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHttpClient("n8n", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }).RemoveAllLoggers();
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = WebhookProtocol.MaxPayloadBytes);
        var app = builder.Build();
        MapEndpoints(app, options, token);
        await app.RunAsync();
    }
    public static void MapEndpoints(WebApplication app, WebhookOptions options, string token)
    {
        app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" }));
        app.MapPost("/invoices", async (HttpContext ctx, IHttpClientFactory clients, TimeProvider clock) =>
        {
            try
            {
                if (!string.Equals(ctx.Request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase)) return Results.StatusCode(415);
                string body;
                try { body = await WebhookSender.BoundedReadAsync(ctx.Request.Body, WebhookProtocol.MaxPayloadBytes, ctx.RequestAborted); }
                catch (JsonException) { return Results.StatusCode(413); }
                catch (System.Text.DecoderFallbackException) { return Results.BadRequest(); }
                var id = ctx.Request.Headers["X-InvoiceDesk-Delivery"].ToString();
                if (ctx.Request.Headers["Idempotency-Key"] != id || !WebhookProtocol.Verify(options, ctx.Request.Headers["X-InvoiceDesk-Key-Id"]!, ctx.Request.Headers["X-InvoiceDesk-Timestamp"]!, id, ctx.Request.Headers["X-InvoiceDesk-Signature"]!, body, clock.GetUtcNow())) return Results.Unauthorized();
                var deliveryId = Guid.Parse(id); var hash = WebhookProtocol.Hash(body);
                if (!WebhookProtocol.IsValidPayload(body, deliveryId)) return Results.UnprocessableEntity();
                using var parsed = JsonDocument.Parse(body);
                using var request = new HttpRequestMessage(HttpMethod.Post, "http://n8n:5678/webhook/invoicedesk-receiver")
                { Content = JsonContent.Create(new { deliveryId, payloadHash = hash, payload = parsed.RootElement }) };
                request.Headers.Add("X-InvoiceDesk-Receiver-Token", token);
                using var response = await clients.CreateClient("n8n").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
                if (!response.IsSuccessStatusCode) return Results.StatusCode(502);
                await using var stream = await response.Content.ReadAsStreamAsync(ctx.RequestAborted);
                var acknowledgement = await WebhookSender.BoundedReadAsync(stream, 16384, ctx.RequestAborted);
                using var ack = JsonDocument.Parse(acknowledgement);
                var root = ack.RootElement;
                if (!root.GetProperty("accepted").GetBoolean()) return Results.Conflict();
                if (root.GetProperty("delivery_id").GetGuid() != deliveryId || root.GetProperty("payload_hash").GetString() != hash) return Results.StatusCode(502);
                return Results.Json(new { accepted = true, deliveryId, payloadHash = hash, duplicateCount = root.GetProperty("duplicate_count").GetInt32() });
            }
            catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested) { return Results.StatusCode(504); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or HttpRequestException or IOException or System.Text.DecoderFallbackException) { return Results.StatusCode(502); }
        });
    }
}
