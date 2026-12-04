using System.Text;
using System.Net;
using InvoiceDesk.Features.PublicDemo;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.SignalR;
using InvoiceDesk.Features.Delivery;
using InvoiceDesk.Features.Purchasing;
using System.Threading.RateLimiting;
using InvoiceDesk.Features.Accounts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using InvoiceDesk.Components;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;

if (args.Contains("--receiver")) { await LocalReceiver.RunAsync(args); return; }
if (args is ["--receiver-healthcheck"])
{
    try { using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) }; Environment.ExitCode = (await client.GetAsync("http://127.0.0.1:8090/health/ready")).IsSuccessStatusCode ? 0 : 1; }
    catch (Exception) { Environment.ExitCode = 1; }
    return;
}

if (args is ["--check-image-codecs"])
{
    foreach (var sample in new[] { ("northstar-scan.png", "image/png"), ("cedar-scan.jpg", "image/jpeg") })
        DocumentValidator.Validate(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "samples", sample.Item1)), sample.Item1, sample.Item2, default);
    Console.WriteLine("PNG and JPEG fixture decoding succeeded.");
    return;
}

if (args is ["--healthcheck"])
{
    try
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
        using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException) { Environment.ExitCode = 1; }
    catch (TaskCanceledException) { Environment.ExitCode = 1; }
    return;
}

var builder = WebApplication.CreateBuilder(args.Where(a => a != "--create-workspace").ToArray());
var demo = builder.Configuration.GetSection("InvoiceDesk:Demo").Get<DemoOptions>() ?? new();
demo.Validate(builder.Configuration, builder.Environment, args.Contains("--create-workspace"));
builder.Services.AddSingleton(demo);
builder.Services.AddSingleton<DemoSessions>();
builder.Services.AddSingleton<DemoHubFilter>();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.WebHost.UseStaticWebAssets();
if (demo.Enabled) builder.WebHost.ConfigureKestrel(o => { o.Limits.MaxRequestBodySize = 32 * 1024; o.Limits.MaxConcurrentConnections = 96; o.Limits.MaxConcurrentUpgradedConnections = 64; o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10); });
builder.Services.AddRazorComponents().AddInteractiveServerComponents(o => { o.DetailedErrors = false; o.DisconnectedCircuitMaxRetained = 30; o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(30); o.MaxBufferedUnacknowledgedRenderBatches = 5; })
    .AddHubOptions(o => { o.MaximumReceiveMessageSize = 32 * 1024; o.MaximumParallelInvocationsPerClient = 1; if (demo.Enabled) o.AddFilter<DemoHubFilter>(); });
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuthenticationStateProvider, WorkspaceAuthenticationState>();
builder.Services.AddScoped<IWorkspaceAccess, WorkspaceAccess>();
builder.Services.AddScoped<MemberService>();
builder.Services.AddScoped<ExtractionControls>();
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    o.AddPolicy("Owner", policy => policy.RequireRole("Owner"));
});
builder.Services.AddIdentityCore<AppUser>(o =>
{
    o.User.RequireUniqueEmail = true; o.Password.RequiredLength = 12;
    o.Lockout.MaxFailedAccessAttempts = 5; o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddRoles<IdentityRole>().AddEntityFrameworkStores<InvoiceDb>().AddSignInManager().AddDefaultTokenProviders();
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
var localHttp = builder.Configuration.GetValue<bool>("InvoiceDesk:AllowLocalHttp");
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "InvoiceDesk.Session"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = localHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromHours(8); o.SlidingExpiration = false; o.LoginPath = "/account/login";
    o.Events.OnValidatePrincipal = async context =>
    {
        await SecurityStampValidator.ValidatePrincipalAsync(context);
        if (context.Principal?.Identity?.IsAuthenticated == true)
        {
            var user = await context.HttpContext.RequestServices.GetRequiredService<UserManager<AppUser>>().GetUserAsync(context.Principal);
            if (user is null || !user.Enabled) { context.RejectPrincipal(); await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme); }
        }
    };
    o.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/documents") || context.Request.Path.StartsWithSegments("/business-reviews") || context.Request.Path.StartsWithSegments("/deliveries") || context.Request.Path.StartsWithSegments("/exports") || context.Request.Path.StartsWithSegments("/samples") || HttpMethods.IsPost(context.Request.Method))
            context.Response.StatusCode = 401;
        else context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    o.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
if (demo.Enabled)
{
    builder.Services.AddAuthentication(o => { o.DefaultAuthenticateScheme = DemoOptions.Scheme; o.DefaultChallengeScheme = DemoOptions.Scheme; o.DefaultSignInScheme = DemoOptions.Scheme; })
        .AddCookie(DemoOptions.Scheme, o =>
        {
            o.Cookie.Name = "InvoiceDesk.PublicDemo"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = localHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(demo.SessionMinutes); o.SlidingExpiration = false; o.LoginPath = "/demo";
            o.Events.OnValidatePrincipal = async ctx => { if (await ctx.HttpContext.RequestServices.GetRequiredService<DemoSessions>().FindAsync(ctx.Principal!) is null) { ctx.RejectPrincipal(); } };
            o.Events.OnRedirectToLogin = ctx => { if (HttpMethods.IsPost(ctx.Request.Method) || ctx.Request.Path.StartsWithSegments("/_blazor") || ctx.Request.Path.StartsWithSegments("/documents") || ctx.Request.Path.StartsWithSegments("/exports") || ctx.Request.Path.StartsWithSegments("/samples") || ctx.Request.Path.StartsWithSegments("/deliveries") || ctx.Request.Path.StartsWithSegments("/business-reviews")) ctx.Response.StatusCode = 401; else ctx.Response.Redirect("/demo"); return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });
}
builder.Services.AddAntiforgery(o => { o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.SecurePolicy = localHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always; });
builder.Services.AddRateLimiter(o => { o.RejectionStatusCode = 429; o.AddPolicy("signin", context => RateLimitPartition.GetFixedWindowLimiter(
    context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
    { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })); });
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("demo-start", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions { PermitLimit = 3, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("demo-reset", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    if (demo.Enabled) o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => ctx.Request.Path.StartsWithSegments("/_framework") || ctx.Request.Path.Value?.EndsWith(".css") == true || ctx.Request.Path.Value?.EndsWith(".js") == true
        ? RateLimitPartition.GetNoLimiter("assets") : RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => { o.ValueLengthLimit = 1024; o.MultipartBodyLengthLimit = 16 * 1024; });
builder.Services.AddSingleton(builder.Configuration.GetSection("InvoiceDesk:Bootstrap").Get<BootstrapOptions>() ?? new());
builder.Services.AddScoped<AccountBootstrap>();
var root = Path.GetFullPath(builder.Configuration["InvoiceDesk:DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
var samples = Path.Combine(AppContext.BaseDirectory, "samples");
var paths = new DataPaths(root, samples);
Directory.CreateDirectory(root);
builder.Services.AddSingleton(paths);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
builder.Services.AddDbContextFactory<InvoiceDb>(o => o.UseSqlite($"Data Source={paths.Database};Default Timeout=10").EnableSensitiveDataLogging(false).EnableDetailedErrors(false));
builder.Services.AddSingleton<DemoExtractor>();
var extractionOptions = builder.Configuration.GetSection("InvoiceDesk:Extraction").Get<ExtractionOptions>() ?? new();
if (extractionOptions.LiveEnabled && !extractionOptions.Ready) throw new InvalidOperationException("Live extraction requires valid server credentials and model configuration.");
builder.Services.AddSingleton(extractionOptions);
builder.Services.AddHttpClient<OpenAiExtractor>(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<IInvoiceExtractor, ExtractionRouter>();
var webhookOptions = builder.Configuration.GetSection("InvoiceDesk:Webhooks").Get<WebhookOptions>() ?? new();
if (webhookOptions.SigningKeys.Keys.Any(k => !webhookOptions.HasKey(k)) || webhookOptions.AllowedHosts.Any(h => Uri.CheckHostName(h) != UriHostNameType.Dns || h.Contains('*') || h.EndsWith('.')) ||
    (webhookOptions.AllowComposeReceiver && !builder.Environment.IsDevelopment())) throw new InvalidOperationException("Invalid webhook key/host settings or non-development local receiver exception.");
builder.Services.AddSingleton(webhookOptions);
builder.Services.AddSingleton<IWebhookDns, WebhookDns>();
builder.Services.AddSingleton(sp => new DestinationPolicy(webhookOptions, sp.GetRequiredService<IWebhookDns>(), builder.Environment.IsDevelopment()));
builder.Services.AddHttpClient<IWebhookSender, WebhookSender>(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(1), ConnectCallback = sp.GetRequiredService<DestinationPolicy>().ConnectAsync }).RemoveAllLoggers();
builder.Services.AddSingleton<DeliveryQueue>();
if (!demo.Enabled) builder.Services.AddHostedService<DeliveryWorker>();
builder.Services.AddScoped<WebhookService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ExtractionRetryPolicy>();
builder.Services.AddSingleton<ExtractionQueue>();
builder.Services.AddHostedService<ExtractionWorker>();
builder.Services.AddScoped<PurchaseOrderService>();
builder.Services.AddScoped<BusinessReviewService>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<DemoSeeder>();
if (demo.Enabled) builder.Services.AddHostedService<DemoCleanupWorker>();
var proxies = builder.Configuration.GetSection("InvoiceDesk:TrustedProxies").Get<string[]>() ?? [];
var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1, RequireHeaderSymmetry = true };
forwarded.KnownIPNetworks.Clear(); forwarded.KnownProxies.Clear();
foreach (var value in proxies) { if (!IPAddress.TryParse(value, out var address)) throw new InvalidOperationException("Trusted proxies must be explicit IP addresses."); forwarded.KnownProxies.Add(address); }
var app = builder.Build();
if (proxies.Length > 0) app.UseForwardedHeaders(forwarded);
if (!localHttp) app.UseHsts();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff"; ctx.Response.Headers["Referrer-Policy"] = "same-origin";
    ctx.Response.Headers.CacheControl = "no-cache, no-store"; ctx.Response.Headers.Pragma = "no-cache"; ctx.Response.Headers.XFrameOptions = "SAMEORIGIN";
    ctx.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
    ctx.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'; base-uri 'self'; form-action 'self'";
    if (demo.Enabled && ctx.Request.Path.StartsWithSegments("/_blazor") && ctx.Request.Headers.Origin.Count > 0)
    {
        if (!Uri.TryCreate(ctx.Request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) || !Uri.TryCreate($"{ctx.Request.Scheme}://{ctx.Request.Host}", UriKind.Absolute, out var expected) ||
            origin.Scheme != expected.Scheme || origin.Host != expected.Host || origin.Port != expected.Port)
        { ctx.Response.StatusCode = 403; return; }
    }
    if (demo.Enabled && ctx.Request.Path.StartsWithSegments("/account")) { ctx.Response.StatusCode = 404; return; }
    await next();
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.MapStaticAssets().AllowAnonymous();
if (demo.Enabled) app.MapPublicDemo(); else app.MapAccounts();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" })).AllowAnonymous();
app.MapGet("/health/ready", async (IDbContextFactory<InvoiceDb> factory, CancellationToken ct) =>
{
    try
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        _ = await db.Invoices.AnyAsync(ct);
        var lastCleanup = app.Services.GetRequiredService<DemoSessions>().LastCleanupUtc;
        if (demo.Enabled && (lastCleanup is null || lastCleanup < app.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime.AddMinutes(-2)))
            return Results.Json(new { status = "unavailable" }, statusCode: 503);
        return Results.Json(new { status = "ready" });
    }
    catch (Exception) when (!ct.IsCancellationRequested)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();
app.MapGet("/documents/{id:guid}", async (Guid id, InvoiceService service, HttpContext ctx) =>
{
    var detail = await service.GetAsync(id, ctx.RequestAborted);
    if (detail is null) return Results.NotFound();
    ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'self'; sandbox";
    ctx.Response.Headers.ContentDisposition = $"inline; filename=invoice-{id:N}{Path.GetExtension(detail.Invoice.StoredKey)}";
    return Results.File(Path.Combine(paths.Documents, detail.Invoice.StoredKey), detail.Invoice.ContentType, enableRangeProcessing: true);
});
app.MapGet("/samples/{filename}", async (string filename, DemoExtractor extractor, CancellationToken ct) =>
{
    if (!(await extractor.FixturesAsync(ct)).Any(x => x.File == filename)) return Results.NotFound();
    return Results.File(Path.Combine(paths.Samples, filename), filename.EndsWith(".png") ? "image/png" : filename.EndsWith(".jpg") ? "image/jpeg" : "application/pdf", filename);
});
app.MapGet("/business-reviews/{id:guid}/{revision:int}", async (Guid id, int revision, BusinessReviewService service, CancellationToken ct) =>
{
    var snapshot = await service.SnapshotAsync(id, revision, ct); if (snapshot is null) return Results.NotFound();
    var json = System.Text.Json.JsonSerializer.Serialize(new { invoiceId = id, revision, reviewedBy = snapshot.ReviewedBy,
        reviewedUtc = DateTime.SpecifyKind(snapshot.ReviewedUtc, DateTimeKind.Utc), exceptionReason = snapshot.ExceptionReason,
        report = System.Text.Json.JsonSerializer.Deserialize<BusinessReport>(snapshot.ReportJson, BusinessReview.Json) }, BusinessReview.Json);
    return Results.File(Encoding.UTF8.GetBytes(json), "application/json", $"business-review-{id:D}-r{revision}.json");
});
app.MapGet("/deliveries/{id:guid}/payload", async (Guid id, WebhookService service, HttpContext ctx, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    try { return Results.File(System.Text.Encoding.UTF8.GetBytes(await service.PayloadAsync(id, ct)), "application/json", $"delivery-{id:D}.json"); }
    catch (InvoiceException) { return Results.NotFound(); }
});
app.MapGet("/exports/{id:guid}/{revision:int}", async (Guid id, int revision, InvoiceService service, CancellationToken ct) =>
{
    var csv = await service.ExportAsync(id, revision, ct);
    return csv is null ? Results.NotFound() : Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"invoice-{id:N}-r{revision}.csv");
});
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
// The EF CLI builds the model without running startup. Runtime always applies real migrations.
await using (var scope = app.Services.CreateAsyncScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<InvoiceDb>>();
    await using var db = await factory.CreateDbContextAsync();
    var sessions = scope.ServiceProvider.GetRequiredService<DemoSessions>(); sessions.CheckDirectory();
    await db.Database.MigrateAsync();
    if (demo.Enabled)
    {
        if (await db.Users.AnyAsync() || await db.Destinations.AnyAsync() || await db.Deliveries.AnyAsync() || await db.Jobs.AnyAsync(j => j.ProviderKind != "Demo fixture") ||
            await db.Invoices.AnyAsync(i => !db.DemoSessions.Any(s => s.WorkspaceId == i.WorkspaceId)) || await db.PurchaseOrders.AnyAsync(p => !db.DemoSessions.Any(s => s.WorkspaceId == p.WorkspaceId)))
            throw new InvalidOperationException("Public demo database contains non-demo data or integrations.");
        await sessions.CleanupAsync();
    }
    else
    {
    var workspaceId = await scope.ServiceProvider.GetRequiredService<AccountBootstrap>().RunAsync(args.Contains("--create-workspace"));
    if (workspaceId is not null) await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedAsync(workspaceId.Value);
    if (args.Contains("--create-workspace")) { Console.WriteLine("Workspace owner created. Credentials were not logged."); return; }
    }
}
app.Run();
public partial class Program { }
