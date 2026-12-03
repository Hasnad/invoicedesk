using System.Text;
using InvoiceDesk.Components;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var root = Path.GetFullPath(builder.Configuration["InvoiceDesk:DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
var samples = Path.Combine(AppContext.BaseDirectory, "samples");
var paths = new DataPaths(root, samples);
Directory.CreateDirectory(root);
builder.Services.AddSingleton(paths);
builder.Services.AddDbContextFactory<InvoiceDb>(o => o.UseSqlite($"Data Source={paths.Database};Default Timeout=10"));
builder.Services.AddSingleton<DemoExtractor>();
builder.Services.AddSingleton<IInvoiceExtractor>(sp => sp.GetRequiredService<DemoExtractor>());
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<DemoSeeder>();
var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.Use(async (ctx, next) => { ctx.Response.Headers.XContentTypeOptions = "nosniff"; ctx.Response.Headers["Referrer-Policy"] = "same-origin"; await next(); });
app.UseAntiforgery();
app.MapStaticAssets();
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
