using System.Text;
using InvoiceDesk.Components;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;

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

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var root = Path.GetFullPath(builder.Configuration["InvoiceDesk:DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
var samples = Path.Combine(AppContext.BaseDirectory, "samples");
var paths = new DataPaths(root, samples);
Directory.CreateDirectory(root);
builder.Services.AddSingleton(paths);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
builder.Services.AddDbContextFactory<InvoiceDb>(o => o.UseSqlite($"Data Source={paths.Database};Default Timeout=10"));
builder.Services.AddSingleton<DemoExtractor>();
builder.Services.AddSingleton<IInvoiceExtractor>(sp => sp.GetRequiredService<DemoExtractor>());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ExtractionRetryPolicy>();
builder.Services.AddSingleton<ExtractionQueue>();
builder.Services.AddHostedService<ExtractionWorker>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<DemoSeeder>();
var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.Use(async (ctx, next) => { ctx.Response.Headers.XContentTypeOptions = "nosniff"; ctx.Response.Headers["Referrer-Policy"] = "same-origin"; await next(); });
app.UseAntiforgery();
app.MapStaticAssets();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (IDbContextFactory<InvoiceDb> factory, CancellationToken ct) =>
{
    try
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        _ = await db.Invoices.AnyAsync(ct);
        return Results.Json(new { status = "ready" });
    }
    catch (Exception) when (!ct.IsCancellationRequested)
    {
        return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});
app.MapGet("/documents/{id:guid}", async (Guid id, InvoiceService service, HttpContext ctx) =>
{
    var detail = await service.GetAsync(id, ctx.RequestAborted);
    if (detail is null) return Results.NotFound();
    ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
    ctx.Response.Headers.ContentDisposition = $"inline; filename=invoice-{id:N}.pdf";
    return Results.File(Path.Combine(paths.Documents, detail.Invoice.StoredKey), "application/pdf", enableRangeProcessing: true);
});
app.MapGet("/samples/{filename}", async (string filename, DemoExtractor extractor, CancellationToken ct) =>
{
    if (!(await extractor.FixturesAsync(ct)).Any(x => x.File == filename)) return Results.NotFound();
    return Results.File(Path.Combine(paths.Samples, filename), "application/pdf", filename);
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
    await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedAsync();
}
app.Run();
public partial class Program { }
