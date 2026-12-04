using System.Net;
using System.Security.Claims;
using System.Text;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Delivery;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Features.PublicDemo;
using InvoiceDesk.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace InvoiceDesk.Tests;

public sealed class DemoClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan duration) => now += duration;
}
public sealed class PublicApp(int capacity = 30, Dictionary<string, string?>? settings = null, string? existingRoot = null) : WebApplicationFactory<Program>
{
    public string Root { get; } = existingRoot ?? Path.Combine(Path.GetTempPath(), "invoicedesk-demo-" + Guid.NewGuid().ToString("N"));
    public DemoClock Clock { get; } = new();
    public DemoLogs Logs { get; } = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production"); builder.UseSetting("AllowedHosts", "localhost"); builder.UseSetting("InvoiceDesk:Demo:Enabled", "true"); builder.UseSetting("InvoiceDesk:Demo:MaxSessions", capacity.ToString());
        builder.UseSetting("InvoiceDesk:DataDirectory", Root); builder.UseSetting("InvoiceDesk:AllowLocalHttp", "false");
        if (settings is not null) foreach (var pair in settings) builder.UseSetting(pair.Key, pair.Value);
        builder.ConfigureLogging(o => { o.ClearProviders(); o.SetMinimumLevel(LogLevel.Trace); o.AddProvider(Logs); });
        builder.ConfigureServices(s => { s.RemoveAll<TimeProvider>(); s.AddSingleton<TimeProvider>(Clock); });
    }
    public HttpClient Browser(bool cookies = true) => CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = cookies });
    public async Task<HttpResponseMessage> Form(HttpClient client, string path, Dictionary<string, string>? fields = null)
    {
        var html = await client.GetStringAsync("/demo"); var token = SecurityApp.Token(html); Assert.NotEmpty(token);
        fields ??= []; fields["__RequestVerificationToken"] = token; return await client.PostAsync(path, new FormUrlEncodedContent(fields));
    }
    public async Task<string> Start(HttpClient client)
    {
        var response = await Form(client, "/demo/start"); Assert.Equal(HttpStatusCode.Redirect, response.StatusCode); Assert.Equal("/invoices", response.Headers.Location!.ToString());
        return response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("InvoiceDesk.PublicDemo=", StringComparison.Ordinal)).Split(';')[0];
    }
    public async Task<DemoSession> Session(string cookie)
    {
        using var scope = Services.CreateScope(); var auth = await scope.ServiceProvider.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(DemoOptions.Scheme); Assert.NotNull(auth);
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(DemoOptions.Scheme);
        var ticket = options.TicketDataFormat.Unprotect(cookie[(cookie.IndexOf('=') + 1)..]); Assert.NotNull(ticket);
        return (await Services.GetRequiredService<DemoSessions>().FindAsync(ticket.Principal))!;
    }
    public async Task<T> AsVisitor<T>(string cookie, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = Services.CreateScope(); var sp = scope.ServiceProvider;
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(DemoOptions.Scheme);
        var ticket = options.TicketDataFormat.Unprotect(cookie[(cookie.IndexOf('=') + 1)..])!;
        ((ServerAuthenticationStateProvider)sp.GetRequiredService<AuthenticationStateProvider>()).SetAuthenticationState(Task.FromResult(new AuthenticationState(ticket.Principal)));
        return await action(sp);
    }
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (existingRoot is null && Directory.Exists(Root)) Directory.Delete(Root, true);
    }
}

public sealed class DemoLogs : ILoggerProvider
{
    public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Capture(Messages);
    public void Dispose() { }
    private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format) => messages.Enqueue(format(state, exception));
    }
}

public class PublicDemoTests
{
    [Fact]
    public async Task VisitorsHaveIsolatedSeededWorkspacesAndSecureNonSlidingCookies()
    {
        await using var app = new PublicApp(); using var a = app.Browser(); using var b = app.Browser();
        var anonymous = await a.GetAsync("/invoices"); Assert.Equal("/demo", anonymous.Headers.Location!.ToString());
        var ca = await app.Start(a); var cb = await app.Start(b); var sa = await app.Session(ca); var sb = await app.Session(cb); Assert.NotEqual(sa.WorkspaceId, sb.WorkspaceId);
        var invoice = await app.AsVisitor(ca, async sp => (await sp.GetRequiredService<InvoiceService>().ListAsync()).First());
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/documents/{invoice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/exports/{invoice.Id}/1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/business-reviews/{invoice.Id}/1")).StatusCode);
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); Assert.Equal(8, await db.Invoices.CountAsync()); Assert.Equal(0, await db.Users.CountAsync()); Assert.Equal(2, await db.PurchaseOrders.CountAsync());
        var cookies = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(DemoOptions.Scheme);
        Assert.True(cookies.Cookie.HttpOnly); Assert.Equal(Microsoft.AspNetCore.Http.SameSiteMode.Strict, cookies.Cookie.SameSite); Assert.Equal(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always, cookies.Cookie.SecurePolicy); Assert.False(cookies.SlidingExpiration);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/settings")).StatusCode); Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/members")).StatusCode); Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/account/login")).StatusCode);
    }

    [Fact]
    public async Task FixtureEndpointRequiresCsrfAndRejectsFilesTraversalAndExtraFields()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); var cookie = await app.Start(client);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/demo/fixtures", new FormUrlEncodedContent(new Dictionary<string, string> { ["fixture"] = "unknown.pdf" }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Form(client, "/demo/fixtures", new() { ["fixture"] = "../../appsettings.json" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Form(client, "/demo/fixtures", new() { ["fixture"] = "unknown.pdf", ["live"] = "true" })).StatusCode);
        var added = await app.Form(client, "/demo/fixtures", new() { ["fixture"] = "unknown.pdf" }); Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        var html = await client.GetStringAsync("/demo"); using var multipart = new MultipartFormDataContent(); multipart.Add(new StringContent(SecurityApp.Token(html)), "__RequestVerificationToken"); multipart.Add(new StringContent("unknown.pdf"), "fixture"); multipart.Add(new ByteArrayContent("not a document"u8.ToArray()), "file", "unknown.pdf");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/demo/fixtures", multipart)).StatusCode);
        var invoices = await app.AsVisitor(cookie, sp => sp.GetRequiredService<InvoiceService>().ListAsync()); Assert.Equal(5, invoices.Count);
        await app.AsVisitor(cookie, async sp => { await Assert.ThrowsAsync<InvoiceException>(() => sp.GetRequiredService<InvoiceService>().UploadAsync(new MemoryStream("blocked"u8.ToArray()), "northstar.pdf", "application/pdf")); return true; });
    }

    [Fact]
    public async Task ResetRevokesOldCookiesDeletesOldFilesAndDoesNotAffectAnotherVisitor()
    {
        await using var app = new PublicApp(); using var a = app.Browser(); using var b = app.Browser(); var ca = await app.Start(a); var cb = await app.Start(b);
        var before = await app.Session(ca); var other = await app.Session(cb); List<string> keys;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync()) keys = await db.Invoices.Where(i => i.WorkspaceId == before.WorkspaceId).Select(i => i.StoredKey).ToListAsync();
        var reset = await app.Form(a, "/demo/reset"); Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode); var freshCookie = reset.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("InvoiceDesk.PublicDemo=", StringComparison.Ordinal)).Split(';')[0];
        var after = await app.Session(freshCookie); Assert.Equal(before.Id, after.Id); Assert.NotEqual(before.WorkspaceId, after.WorkspaceId); Assert.Equal(before.ExpiresUtc, after.ExpiresUtc); Assert.Equal(1, after.ResetCount);
        using var stale = app.Browser(false); stale.DefaultRequestHeaders.Add("Cookie", ca); Assert.Equal(HttpStatusCode.Redirect, (await stale.GetAsync("/invoices")).StatusCode);
        Assert.All(keys, key => Assert.False(File.Exists(Path.Combine(app.Root, "documents", key))));
        await using var db2 = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); Assert.False(await db2.Invoices.AnyAsync(i => i.WorkspaceId == before.WorkspaceId)); Assert.Equal(4, await db2.Invoices.CountAsync(i => i.WorkspaceId == other.WorkspaceId));
    }

    [Fact]
    public async Task ExpiryDeniesAccessImmediatelyAndCleanupRemovesDependentRecordsAndOrphans()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); var cookie = await app.Start(client); var session = await app.Session(cookie);
        var invoice = await app.AsVisitor(cookie, async sp => (await sp.GetRequiredService<InvoiceService>().ListAsync()).First());
        var orphan = Path.Combine(app.Root, "documents", "orphan.tmp"); await File.WriteAllTextAsync(orphan, "synthetic orphan"); File.SetLastWriteTimeUtc(orphan, app.Clock.GetUtcNow().UtcDateTime.AddMinutes(-3));
        app.Clock.Advance(TimeSpan.FromMinutes(31)); Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/documents/{invoice.Id}")).StatusCode);
        await app.Services.GetRequiredService<DemoSessions>().CleanupAsync();
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); Assert.False(await db.Workspaces.AnyAsync(w => w.Id == session.WorkspaceId));
        Assert.Equal(0, await db.Invoices.CountAsync()); Assert.Equal(0, await db.BusinessReviews.CountAsync()); Assert.Equal(0, await db.PurchaseOrders.CountAsync()); Assert.Equal(0, await db.Jobs.CountAsync()); Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.Root, "documents")));
    }

    [Fact]
    public async Task CapacityIsReservedAtomicallyAndResetBudgetDoesNotExtendExpiry()
    {
        await using var app = new PublicApp(1); using var a = app.Browser(); using var b = app.Browser(); var cookie = await app.Start(a); var original = await app.Session(cookie);
        var full = await app.Form(b, "/demo/start"); Assert.Equal("/demo?result=capacity", full.Headers.Location!.ToString());
        for (var n = 0; n < 3; n++) Assert.Equal("/invoices", (await app.Form(a, "/demo/reset")).Headers.Location!.ToString());
        Assert.Equal("/demo?result=reset-limit", (await app.Form(a, "/demo/reset")).Headers.Location!.ToString());
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); var current = await db.DemoSessions.SingleAsync(); Assert.Equal(original.ExpiresUtc, current.ExpiresUtc); Assert.Equal(3, current.ResetCount);
    }

    [Fact]
    public async Task MutationsAndRevisionCountsAreBoundedAndDraftStorageCannotBeInflated()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); var cookie = await app.Start(client); var session = await app.Session(cookie);
        await app.AsVisitor(cookie, async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>(); var approved = (await invoices.ListAsync()).Single(i => i.Revisions.Any(r => r.State == "Approved"));
            for (var revision = 1; revision < DemoOptions.MaxRevisions; revision++) { var d = (await invoices.GetAsync(approved.Id))!; await invoices.ReopenAsync(approved.Id, d.Invoice.Version); d = (await invoices.GetAsync(approved.Id))!; await invoices.SaveAsync(approved.Id, Draft.From(d.Revision), d.Invoice.Version, true); }
            var latest = (await invoices.GetAsync(approved.Id))!; await Assert.ThrowsAsync<InvoiceException>(() => invoices.ReopenAsync(approved.Id, latest.Invoice.Version));
            var editable = (await invoices.ListAsync()).First(i => i.Id != approved.Id); var edit = (await invoices.GetAsync(editable.Id))!; var draft = Draft.From(edit.Revision); draft.SupplierName = new string('x', 201);
            await Assert.ThrowsAsync<InvoiceException>(() => invoices.SaveAsync(editable.Id, draft, edit.Invoice.Version, false));
            await using var db = await sp.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); await db.DemoSessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.MutationCount, DemoOptions.MaxMutations));
            await Assert.ThrowsAsync<InvoiceException>(() => invoices.ExportAsync(approved.Id, 1)); return true;
        });
    }

    [Fact]
    public async Task DirectIntegrationServicesAreBlockedBeforeAnyHttpRequest()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); var cookie = await app.Start(client);
        await app.AsVisitor(cookie, async sp =>
        {
            var hooks = sp.GetRequiredService<WebhookService>(); await Assert.ThrowsAsync<InvoiceException>(() => hooks.AddDestinationAsync("Denied", "https://example.com/hook", "key"));
            await Assert.ThrowsAsync<InvoiceException>(() => hooks.QueueAsync(Guid.NewGuid(), 1, Guid.NewGuid())); await Assert.ThrowsAsync<InvoiceException>(() => hooks.RetryAsync(Guid.NewGuid()));
            await Assert.ThrowsAsync<InvoiceException>(() => hooks.PayloadAsync(Guid.NewGuid()));
            await Assert.ThrowsAsync<ExtractionFailure>(() => sp.GetRequiredService<OpenAiExtractor>().ExtractAsync(new("ignored", "not-opened", "application/pdf", "OpenAI", "fake")));
            var result = await sp.GetRequiredService<IWebhookSender>().SendAsync(new ExportDelivery(), default); Assert.Equal("DemoRestricted", result.Code);
            await Assert.ThrowsAsync<InvoiceException>(() => sp.GetRequiredService<IWorkspaceAccess>().RequireAsync(owner: true)); return true;
        });
    }

    [Theory]
    [InlineData("InvoiceDesk:Extraction:ApiKey", "redaction-test-secret")]
    [InlineData("InvoiceDesk:Extraction:LiveEnabled", "true")]
    [InlineData("InvoiceDesk:Bootstrap:OwnerEmail", "owner@invoicedesk.example")]
    [InlineData("InvoiceDesk:Webhooks:SigningKeys:local", "secret-with-at-least-thirty-two-characters")]
    [InlineData("InvoiceDesk:Demo:SessionMinutes", "120")]
    [InlineData("InvoiceDesk:TrustedProxies:0", "*")]
    [InlineData("AllowedHosts", "*")]
    public async Task UnsafePublicConfigurationFailsClosedWithoutEchoingValues(string name, string value)
    {
        await using var app = new PublicApp(settings: new() { [name] = value }); var error = Assert.ThrowsAny<Exception>(() => app.Browser()); Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public async Task PublicProfileRefusesAnExistingAccountDatabase()
    {
        await using var normal = new SecurityApp(); var root = normal.Services.GetRequiredService<DataPaths>().Root;
        await using var demo = new PublicApp(existingRoot: root); Assert.ThrowsAny<Exception>(() => demo.Browser());
        await using var db = await normal.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); Assert.True(await db.Users.AnyAsync()); Assert.False(File.Exists(Path.Combine(root, ".public-demo")));
    }

    [Fact]
    public async Task StartAndResetRejectMissingAntiforgeryAndReadinessDoesNotExposeData()
    {
        await using var app = new PublicApp(); using var client = app.Browser();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/demo/start", new StringContent(""))).StatusCode);
        Assert.Equal("{\"status\":\"ready\"}", await client.GetStringAsync("/health/ready"));
        await app.Start(client); Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/demo/reset", new StringContent(""))).StatusCode);
    }
    [Fact]
    public async Task StartRateLimitIgnoresSpoofedForwardedAddressesAndForeignHubOriginsAreDenied()
    {
        await using var app = new PublicApp();
        for (var n = 0; n < 3; n++) { using var c = app.Browser(); c.DefaultRequestHeaders.Add("X-Forwarded-For", $"203.0.113.{n + 1}"); await app.Start(c); }
        using var fourth = app.Browser(); fourth.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.1"); Assert.Equal(HttpStatusCode.TooManyRequests, (await app.Form(fourth, "/demo/start")).StatusCode);
        using var bad = app.Browser(); bad.DefaultRequestHeaders.Add("Origin", "https://foreign.example"); Assert.Equal(HttpStatusCode.Forbidden, (await bad.PostAsync("/_blazor/negotiate?negotiateVersion=1", new StringContent(""))).StatusCode);
    }
    [Fact]
    public async Task StaleCleanupFailsReadinessUntilCleanupSucceeds()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        app.Clock.Advance(TimeSpan.FromMinutes(3)); Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        await app.Services.GetRequiredService<DemoSessions>().CleanupAsync(); Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }
    [Fact]
    public async Task EndingAVisitDeletesItsWorkspaceAndRevokesItsCookie()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); var cookie = await app.Start(client); var session = await app.Session(cookie);
        Assert.Equal("/demo", (await app.Form(client, "/demo/leave")).Headers.Location!.ToString()); using var stale = app.Browser(false); stale.DefaultRequestHeaders.Add("Cookie", cookie); Assert.Equal(HttpStatusCode.Redirect, (await stale.GetAsync("/invoices")).StatusCode);
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); Assert.False(await db.Workspaces.AnyAsync(w => w.Id == session.WorkspaceId));
    }

    [Fact]
    public async Task RequestQueriesAndStoredFieldsAreNotWrittenToLogs()
    {
        await using var app = new PublicApp(); using var client = app.Browser(); var cookie = await app.Start(client);
        const string marker = "synthetic_sensitive_redaction_marker";
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/invoices?q=" + marker)).StatusCode);
        await app.AsVisitor(cookie, async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>(); var invoice = (await service.ListAsync()).First(i => i.Revisions.Any(r => r.State == "Draft")); var d = (await service.GetAsync(invoice.Id))!;
            var draft = Draft.From(d.Revision); draft.SupplierName = marker; await service.SaveAsync(invoice.Id, draft, d.Invoice.Version, false); return true;
        });
        Assert.DoesNotContain(app.Logs.Messages, text => text.Contains(marker, StringComparison.Ordinal));
    }
    [Fact]
    public async Task ConcurrentSessionCreationCannotOverbookCapacity()
    {
        await using var app = new PublicApp(1); using var a = app.Browser(); using var b = app.Browser();
        var responses = await Task.WhenAll(app.Form(a, "/demo/start"), app.Form(b, "/demo/start")); Assert.Single(responses, r => r.Headers.Location?.ToString() == "/invoices");
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<InvoiceDb>>().CreateDbContextAsync(); Assert.Equal(1, await db.DemoSessions.CountAsync()); Assert.Equal(4, await db.Invoices.CountAsync());
    }

    [Fact]
    public async Task PublicProfileRefusesExistingFilesEvenWhenThereIsNoDatabase()
    {
        var root = Path.Combine(Path.GetTempPath(), "invoicedesk-refuse-files-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Path.Combine(root, "documents"));
        var file = Path.Combine(root, "documents", "synthetic-existing.txt"); await File.WriteAllTextAsync(file, "existing synthetic data must survive");
        try
        {
            await using var app = new PublicApp(existingRoot: root); Assert.ThrowsAny<Exception>(() => app.Browser()); Assert.True(File.Exists(file)); Assert.False(File.Exists(Path.Combine(root, ".public-demo")));
        }
        finally { Directory.Delete(root, true); }
    }

}
