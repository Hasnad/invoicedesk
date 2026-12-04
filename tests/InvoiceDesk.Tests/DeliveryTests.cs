using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Delivery;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InvoiceDesk.Tests;

public class DeliveryTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
    }
    private sealed class Dns(params string[] addresses) : IWebhookDns
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());
    }
    private sealed class Sender(Func<ExportDelivery, CancellationToken, Task<DeliveryResult>> send) : IWebhookSender
    { public Task<DeliveryResult> SendAsync(ExportDelivery d, CancellationToken ct) => send(d, ct); }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request)); }
    private static WebhookOptions Options() => new() { AllowedHosts = ["hooks.example"], SigningKeys = new() { ["localn8n"] = new string('s', 48) } };
    private static DestinationPolicy Policy(WebhookOptions o) => new(o, new Dns("8.8.8.8"), false);
    private static WebhookService Service(Store s, Clock clock, WebhookOptions o, TestAccess? access = null, DestinationPolicy? policy = null) => new(s, access ?? new(), policy ?? Policy(o), o, s.Extractor, clock);
    private static async Task<(Guid Invoice, Guid Delivery)> Enqueue(Store s, Clock clock, WebhookOptions o)
    {
        var upload = await s.Upload(); var d = (await s.Service.GetAsync(upload.Id))!;
        await s.Service.SaveAsync(upload.Id, Draft.From(d.Revision), d.Invoice.Version, true);
        var service = Service(s, clock, o); await service.AddDestinationAsync("Receiver", "https://hooks.example/invoices", "localn8n");
        return (upload.Id, await service.QueueAsync(upload.Id, 1, (await service.DestinationsAsync()).Single().Id));
    }
    private static async Task<ExportDelivery> Read(Store s, Guid id) { await using var db = s.CreateDbContext(); return await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == id); }

    [Fact]
    public async Task SnapshotIsUniqueImmutableAndSurvivesReopeningAndMigration()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (invoice, id) = await Enqueue(s, c, o);
        var service = Service(s, c, o); var destination = (await service.DestinationsAsync()).Single(); var original = await Read(s, id);
        var duplicates = await Task.WhenAll(Task.Run(() => service.QueueAsync(invoice, 1, destination.Id)), Task.Run(() => service.QueueAsync(invoice, 1, destination.Id)));
        Assert.All(duplicates, d => Assert.Equal(id, d));
        var approved = (await s.Service.GetAsync(invoice))!; await s.Service.ReopenAsync(invoice, approved.Invoice.Version);
        Assert.Equal(id, await service.QueueAsync(invoice, 1, destination.Id));
        await Assert.ThrowsAsync<InvoiceException>(() => service.QueueAsync(invoice, 2, destination.Id));
        await using var db = s.CreateDbContext();
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Deliveries SET PayloadJson='changed' WHERE Id={id}"));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Destinations SET Url='https://elsewhere.example' WHERE Id={destination.Id}"));
        await db.Database.MigrateAsync(); Assert.Equal(original.PayloadJson, await service.PayloadAsync(id));
        Assert.True(WebhookProtocol.IsValidPayload(original.PayloadJson, id)); Assert.Equal(WebhookProtocol.Hash(original.PayloadJson), original.PayloadHash);
        var newDraft = (await s.Service.GetAsync(invoice))!; await s.Service.SaveAsync(invoice, Draft.From(newDraft.Revision), newDraft.Invoice.Version, true);
        Assert.NotEqual(id, await service.QueueAsync(invoice, 2, destination.Id));
    }

    [Fact]
    public async Task FirstConcurrentQueueHasOneSnapshotAndEvent()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (invoice, _) = await Enqueue(s, c, o);
        var service = Service(s, c, o); await service.AddDestinationAsync("Second receiver", "https://hooks.example/second", "localn8n");
        var destination = (await service.DestinationsAsync()).Single(d => d.Name == "Second receiver");
        var ids = await Task.WhenAll(Task.Run(() => service.QueueAsync(invoice, 1, destination.Id)), Task.Run(() => service.QueueAsync(invoice, 1, destination.Id)));
        Assert.Equal(ids[0], ids[1]); await using var db = s.CreateDbContext();
        Assert.Single(await db.Deliveries.Where(d => d.DestinationId == destination.Id).ToListAsync());
        Assert.Equal(2, await db.Activity.CountAsync(a => a.InvoiceId == invoice && a.Action == "Webhook queued"));
    }
    [Fact]
    public async Task PayloadDownloadRequiresRealCookieAndCorrectWorkspace()
    {
        await using var app = new SecurityApp(); using var anonymous = app.Browser();
        var id = await app.AsUser(SecurityApp.Owner, async sp =>
        {
            var factory = sp.GetRequiredService<IDbContextFactory<InvoiceDb>>(); await using var db = await factory.CreateDbContextAsync();
            var revision = await db.Revisions.SingleAsync(r => r.State == "Approved");
            var invoice = await db.Invoices.SingleAsync(i => i.Id == revision.InvoiceId);
            var destination = new WebhookDestination { WorkspaceId = invoice.WorkspaceId, Name = "Synthetic test", Url = "https://hooks.example/invoices", KeyName = "test" };
            db.Destinations.Add(destination); var delivery = new ExportDelivery { InvoiceId = invoice.Id, RevisionId = revision.Id, DestinationId = destination.Id, State = "Delivered", PayloadJson = "{\"synthetic\":true}", PayloadHash = WebhookProtocol.Hash("{\"synthetic\":true}") };
            db.Deliveries.Add(delivery); await db.SaveChangesAsync(); return delivery.Id;
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/deliveries/{id}/payload")).StatusCode);
        using var owner = app.Browser(); await SecurityApp.Login(owner); var response = await owner.GetAsync($"/deliveries/{id}/payload");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore); Assert.Equal("{\"synthetic\":true}", await response.Content.ReadAsStringAsync());
        await app.AddUser("other@invoicedesk.example", Guid.NewGuid(), "Operator"); using var other = app.Browser(); await SecurityApp.Login(other, "other@invoicedesk.example");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/deliveries/{id}/payload")).StatusCode);
    }

    [Fact]
    public async Task OwnerSettingsWorkspaceIsolationAndStaleToggleAreEnforced()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (invoice, id) = await Enqueue(s, c, o);
        var owner = Service(s, c, o); var dest = (await owner.DestinationsAsync()).Single(); var op = Service(s, c, o, new(isOwner: false));
        await Assert.ThrowsAsync<InvoiceException>(() => op.AddDestinationAsync("Other", dest.Url, dest.KeyName));
        await Assert.ThrowsAsync<InvoiceException>(() => op.ToggleAsync(dest.Id, dest.Version));
        Assert.Equal(id, await op.QueueAsync(invoice, 1, dest.Id));
        var foreign = Service(s, c, o, new(Guid.NewGuid())); Assert.Empty(await foreign.DestinationsAsync()); Assert.Empty((await foreign.HistoryAsync(invoice)).Deliveries);
        await Assert.ThrowsAsync<InvoiceException>(() => foreign.QueueAsync(invoice, 1, dest.Id));
        await Assert.ThrowsAsync<InvoiceException>(() => foreign.RetryAsync(id)); await Assert.ThrowsAsync<InvoiceException>(() => foreign.PayloadAsync(id));
        await owner.ToggleAsync(dest.Id, dest.Version);
        await Assert.ThrowsAsync<InvoiceException>(() => owner.ToggleAsync(dest.Id, dest.Version));
        await Assert.ThrowsAsync<InvoiceException>(() => op.QueueAsync(invoice, 1, dest.Id));
    }

    [Fact]
    public async Task ConditionalClaimsRecoverExpiredLeasesAndRejectStaleCompletion()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (_, id) = await Enqueue(s, c, o);
        var q = new DeliveryQueue(s, new Sender((_, _) => Task.FromResult(new DeliveryResult(true, false, "Acknowledged", 200))), c, new());
        var claims = await Task.WhenAll(Task.Run(() => q.ClaimAsync()), Task.Run(() => q.ClaimAsync())); var first = Assert.Single(claims, x => x is not null)!;
        Assert.Null(await q.ClaimAsync()); c.Advance(121); Assert.False(await q.CompleteAsync(first, new(true, false, "Acknowledged")));
        var second = (await q.ClaimAsync())!; Assert.NotEqual(first.LeaseToken, second.LeaseToken);
        Assert.False(await q.CompleteAsync(first, new(true, false, "Acknowledged")));
        Assert.True(await q.CompleteAsync(second, new(true, false, "Acknowledged", 200))); Assert.Equal("Delivered", (await Read(s, id)).State);
        var history = await Service(s, c, o).HistoryAsync(first.InvoiceId); Assert.Contains(history.Attempts, a => a.ResultCode == "LeaseExpired");
    }

    [Fact]
    public async Task LostAcknowledgementRepeatsSamePayloadAndKeyWithoutRepeatingReceiverEffect()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (_, id) = await Enqueue(s, c, o);
        var receipts = new Dictionary<Guid, string>(); var calls = 0;
        var q = new DeliveryQueue(s, new Sender((d, _) =>
        {
            calls++; if (receipts.TryGetValue(d.Id, out var body)) Assert.Equal(body, d.PayloadJson); else receipts.Add(d.Id, d.PayloadJson);
            return Task.FromResult(calls == 1 ? new DeliveryResult(false, true, "Timeout") : new DeliveryResult(true, false, "Acknowledged", 200));
        }), c, new());
        Assert.True(await q.RunOneAsync()); Assert.Equal("Queued", (await Read(s, id)).State); Assert.False(await q.RunOneAsync());
        c.Advance(10); Assert.True(await q.RunOneAsync()); Assert.Equal(2, calls); Assert.Single(receipts); Assert.Equal("Delivered", (await Read(s, id)).State);
    }

    [Fact]
    public async Task RetriesAreBoundedAndOperatorRetryPreservesSnapshotAndAttemptsHistory()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (_, id) = await Enqueue(s, c, o); var before = await Read(s, id);
        var q = new DeliveryQueue(s, new Sender((_, _) => Task.FromResult(new DeliveryResult(false, true, "ReceiverUnavailable", 503))), c, new());
        for (var i = 0; i < 4; i++) { Assert.True(await q.RunOneAsync()); c.Advance(400); }
        Assert.False(await q.RunOneAsync()); var failed = await Read(s, id); Assert.Equal("Failed", failed.State); Assert.Equal(4, failed.Attempts);
        var service = Service(s, c, o, new(isOwner: false)); await service.RetryAsync(id); var after = await Read(s, id);
        Assert.Equal(before.PayloadJson, after.PayloadJson); Assert.Equal(before.Id, after.Id); Assert.Equal(0, after.Attempts);
        Assert.Equal(4, (await service.HistoryAsync(before.InvoiceId)).Attempts.Count);
        var dest = (await service.DestinationsAsync()).Single(); await Service(s, c, o).ToggleAsync(dest.Id, dest.Version);
        Assert.False(await q.RunOneAsync()); Assert.Equal("DestinationDisabled", (await Read(s, id)).ErrorCode);
        await Assert.ThrowsAsync<InvoiceException>(() => service.RetryAsync(id));
    }

    [Fact]
    public async Task PermanentFailureAndShutdownDoNotLoseDurableWork()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (_, id) = await Enqueue(s, c, o);
        var q = new DeliveryQueue(s, new Sender((_, _) => Task.FromResult(new DeliveryResult(false, false, "ReceiverRejected", 401))), c, new());
        await q.RunOneAsync(); Assert.Equal("Failed", (await Read(s, id)).State); await Service(s, c, o).RetryAsync(id);
        using var cancel = new CancellationTokenSource();
        q = new(s, new Sender((_, ct) => { cancel.Cancel(); ct.ThrowIfCancellationRequested(); throw new Exception(); }), c, new());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => q.RunOneAsync(cancel.Token)); Assert.Equal("Processing", (await Read(s, id)).State);
        c.Advance(121); Assert.NotNull(await q.ClaimAsync());
    }

    [Theory]
    [InlineData("http://hooks.example/invoices")][InlineData("https://hooks.example:444/invoices")]
    [InlineData("https://user:pass@hooks.example/invoices")][InlineData("https://hooks.example/invoices?q=secret")]
    [InlineData("https://hooks.example/invoices#x")][InlineData("https://8.8.8.8/invoices")]
    [InlineData("https://sub.hooks.example/invoices")][InlineData("https://hooks.example./invoices")]
    [InlineData("http://receiver:8090/invoices")][InlineData("https://localhost/invoices")]
    public void UnsafeDestinationUrlsAreRejected(string url) => Assert.Throws<InvoiceException>(() => Policy(Options()).Validate(url));

    [Theory]
    [InlineData("127.0.0.1")][InlineData("10.1.2.3")][InlineData("172.16.4.5")][InlineData("192.168.1.2")][InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")][InlineData("192.0.2.1")][InlineData("198.51.100.1")][InlineData("203.0.113.1")][InlineData("198.18.0.1")][InlineData("224.0.0.1")]
    [InlineData("::1")][InlineData("::ffff:127.0.0.1")][InlineData("fc00::1")][InlineData("fe80::1")][InlineData("2001:db8::1")][InlineData("2002:7f00:1::1")]
    public async Task PrivateReservedAndMixedDnsAreRejected(string address)
    {
        Assert.False(DestinationPolicy.IsPublic(IPAddress.Parse(address)));
        var p = new DestinationPolicy(Options(), new Dns("8.8.8.8", address), false);
        await Assert.ThrowsAsync<InvoiceException>(() => p.ResolveAsync(p.Validate("https://hooks.example/invoices"), default));
    }
    [Fact]
    public async Task ComposeExceptionRequiresDevelopmentFlagAndExactDestination()
    {
        var o = Options(); o.AllowComposeReceiver = true; var p = new DestinationPolicy(o, new Dns("172.20.0.4"), true);
        await p.ResolveAsync(p.Validate(DestinationPolicy.ComposeUrl), default);
        Assert.Throws<InvoiceException>(() => new DestinationPolicy(o, new Dns("172.20.0.4"), false).Validate(DestinationPolicy.ComposeUrl));
        Assert.Throws<InvoiceException>(() => p.Validate("http://receiver:8090/other"));
        o.AllowComposeReceiver = false; Assert.Throws<InvoiceException>(() => p.Validate(DestinationPolicy.ComposeUrl));
        Assert.True(DestinationPolicy.IsPublic(IPAddress.Parse("2606:4700:4700::1111")));
    }

    private sealed class RebindingDns : IWebhookDns
    {
        public int Calls;
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse(++Calls == 1 ? "8.8.8.8" : "127.0.0.1") });
    }
    [Fact]
    public async Task ConnectionTimeDnsRejectsRebindingBeforeOpeningSocket()
    {
        var o = Options(); var dns = new RebindingDns(); var p = new DestinationPolicy(o, dns, false);
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = p.ConnectAsync });
        var d = new ExportDelivery { DestinationUrl = "https://hooks.example/invoices", KeyName = "localn8n", PayloadJson = "{}", PayloadHash = WebhookProtocol.Hash("{}") };
        var result = await new WebhookSender(client, p, o, TimeProvider.System).SendAsync(d, default);
        Assert.Equal("DestinationBlocked", result.Code); Assert.False(result.Transient); Assert.Equal(2, dns.Calls);
    }
    [Fact]
    public async Task LocalReceiverCannotQueueUnknownUploadedDocument()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); o.AllowComposeReceiver = true;
        var policy = new DestinationPolicy(o, new Dns("172.20.0.4"), true); var service = Service(s, c, o, policy: policy);
        var upload = await s.Upload("unknown.pdf"); var detail = (await s.Service.GetAsync(upload.Id))!;
        await s.Service.SaveAsync(upload.Id, RulesTests.Valid(), detail.Invoice.Version, true);
        await using (var db = s.CreateDbContext()) { var invoice = await db.Invoices.SingleAsync(i => i.Id == upload.Id); invoice.FileHash = "synthetic-but-not-packaged"; await db.SaveChangesAsync(); }
        await service.AddDestinationAsync("Local", DestinationPolicy.ComposeUrl, "localn8n");
        var destinationId = (await service.DestinationsAsync()).Single().Id;
        await Assert.ThrowsAsync<InvoiceException>(() => service.QueueAsync(upload.Id, 1, destinationId));
        Assert.Empty((await service.HistoryAsync(upload.Id)).Deliveries);
    }

    [Fact]
    public void SignaturesBindKeyTimestampDeliveryAndExactBodyAndRejectReplay()
    {
        var o = Options(); var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow; var t = now.ToUnixTimeSeconds(); var body = "{\"amount\":1.01}";
        var sig = WebhookProtocol.Sign(o.SigningKeys["localn8n"], "localn8n", t, id, WebhookProtocol.Hash(body));
        Assert.True(WebhookProtocol.Verify(o, "localn8n", t.ToString(), id.ToString(), sig, body, now));
        Assert.False(WebhookProtocol.Verify(o, "localn8n", t.ToString(), id.ToString(), sig, body + " ", now));
        Assert.False(WebhookProtocol.Verify(o, "localn8n", t.ToString(), Guid.NewGuid().ToString(), sig, body, now));
        Assert.False(WebhookProtocol.Verify(o, "localn8n", (t + 1).ToString(), id.ToString(), sig, body, now));
        Assert.False(WebhookProtocol.Verify(o, "missing", t.ToString(), id.ToString(), sig, body, now));
        Assert.False(WebhookProtocol.Verify(o, "localn8n", t.ToString(), id.ToString(), sig, body, now.AddSeconds(301)));
        Assert.False(WebhookProtocol.Verify(o, "localn8n", t.ToString(), id.ToString(), sig, body, now.AddSeconds(-301)));
    }

    [Theory]
    [InlineData(302, false, "RedirectRejected")][InlineData(400, false, "ReceiverRejected")][InlineData(401, false, "ReceiverRejected")]
    [InlineData(429, true, "ReceiverUnavailable")][InlineData(503, true, "ReceiverUnavailable")]
    public async Task SenderClassifiesHttpFailuresWithoutFollowingRedirects(int status, bool transient, string code)
    {
        var o = Options(); using var client = new HttpClient(new Handler(_ => { var r = new HttpResponseMessage((HttpStatusCode)status); r.Headers.TryAddWithoutValidation("Retry-After", "9999"); return r; }));
        var d = new ExportDelivery { DestinationUrl = "https://hooks.example/invoices", KeyName = "localn8n", PayloadJson = "{}", PayloadHash = WebhookProtocol.Hash("{}") };
        var result = await new WebhookSender(client, Policy(o), o, TimeProvider.System).SendAsync(d, default);
        Assert.Equal(transient, result.Transient); Assert.Equal(code, result.Code); if (transient) Assert.Equal(TimeSpan.FromSeconds(300), result.RetryAfter);
    }

    [Fact]
    public async Task SenderRequiresMatchingBoundedAckAndSignsEveryAttempt()
    {
        var o = Options(); var c = new Clock(); var d = new ExportDelivery { DestinationUrl = "https://hooks.example/invoices", KeyName = "localn8n", PayloadJson = "{}", PayloadHash = WebhookProtocol.Hash("{}") };
        var body = "{}"; var calls = 0;
        using var client = new HttpClient(new Handler(r =>
        {
            calls++; Assert.Equal(d.Id.ToString(), r.Headers.GetValues("Idempotency-Key").Single());
            Assert.True(WebhookProtocol.Verify(o, "localn8n", r.Headers.GetValues("X-InvoiceDesk-Timestamp").Single(), d.Id.ToString(), r.Headers.GetValues("X-InvoiceDesk-Signature").Single(), "{}", c.Now));
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }));
        var sender = new WebhookSender(client, Policy(o), o, c);
        Assert.Equal("InvalidAcknowledgement", (await sender.SendAsync(d, default)).Code);
        body = new string('x', 17000); Assert.Equal("InvalidAcknowledgement", (await sender.SendAsync(d, default)).Code);
        body = JsonSerializer.Serialize(new { accepted = true, deliveryId = Guid.NewGuid(), payloadHash = d.PayloadHash }); Assert.False((await sender.SendAsync(d, default)).Success);
        body = JsonSerializer.Serialize(new { accepted = true, deliveryId = d.Id, payloadHash = d.PayloadHash }); c.Advance(10); Assert.True((await sender.SendAsync(d, default)).Success);
        var blocked = new WebhookSender(client, new(o, new Dns("127.0.0.1"), false), o, c); Assert.Equal("DestinationBlocked", (await blocked.SendAsync(d, default)).Code); Assert.Equal(4, calls);
    }

    [Fact]
    public async Task ReceiverRejectsSignatureBeforeN8nAndValidatesDurableAcknowledgement()
    {
        await using var s = new Store(); await s.Init(); var c = new Clock(); var o = Options(); var (_, id) = await Enqueue(s, c, o); var d = await Read(s, id); var forwards = 0; var accept = true;
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer(); builder.Logging.ClearProviders(); builder.Services.AddSingleton<TimeProvider>(c);
        builder.Services.AddHttpClient("n8n").ConfigurePrimaryHttpMessageHandler(() => new Handler(r =>
        {
            forwards++; Assert.Equal("private-token", r.Headers.GetValues("X-InvoiceDesk-Receiver-Token").Single());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { accepted = accept, delivery_id = id, payload_hash = d.PayloadHash, duplicate_count = forwards - 1 }) };
        }));
        await using var app = builder.Build(); LocalReceiver.MapEndpoints(app, o, "private-token"); await app.StartAsync(); using var client = app.GetTestClient();
        HttpRequestMessage Request(bool valid = true)
        {
            var r = new HttpRequestMessage(HttpMethod.Post, "/invoices") { Content = new StringContent(d.PayloadJson, Encoding.UTF8, "application/json") };
            var t = c.Now.ToUnixTimeSeconds(); r.Headers.Add("Idempotency-Key", id.ToString()); r.Headers.Add("X-InvoiceDesk-Delivery", id.ToString()); r.Headers.Add("X-InvoiceDesk-Key-Id", "localn8n"); r.Headers.Add("X-InvoiceDesk-Timestamp", t.ToString());
            r.Headers.Add("X-InvoiceDesk-Signature", valid ? WebhookProtocol.Sign(o.SigningKeys["localn8n"], "localn8n", t, id, d.PayloadHash) : "v1=" + new string('0', 64)); return r;
        }
        using var bad = await client.SendAsync(Request(false)); Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode); Assert.Equal(0, forwards);
        using var first = await client.SendAsync(Request()); using var duplicate = await client.SendAsync(Request()); Assert.Equal(HttpStatusCode.OK, first.StatusCode); Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode); Assert.Equal(2, forwards);
        accept = false; using var conflict = await client.SendAsync(Request()); Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }
}
