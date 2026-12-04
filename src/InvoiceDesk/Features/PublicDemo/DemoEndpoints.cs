using System.Security.Claims;
using InvoiceDesk.Features.Invoices;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace InvoiceDesk.Features.PublicDemo;

public static class DemoEndpoints
{
    public static void MapPublicDemo(this WebApplication app)
    {
        app.MapPost("/demo/start", async (HttpContext ctx, IAntiforgery csrf, DemoSessions sessions) =>
        {
            if (!await ValidForm(ctx, csrf)) return Results.BadRequest(new { error = "Invalid form token." });
            if (await sessions.FindAsync(ctx.User, ctx.RequestAborted) is not null) return Results.Redirect("/invoices");
            try { await SignIn(ctx, await sessions.StartAsync(ctx.RequestAborted)); return Results.Redirect("/invoices"); }
            catch (InvoiceException) { return Results.Redirect("/demo?result=capacity"); }
        }).AllowAnonymous().RequireRateLimiting("demo-start");
        app.MapPost("/demo/reset", async (HttpContext ctx, IAntiforgery csrf, DemoSessions sessions) =>
        {
            if (!await ValidForm(ctx, csrf)) return Results.BadRequest(new { error = "Invalid form token." });
            try { await SignIn(ctx, await sessions.ResetAsync(ctx.User, ctx.RequestAborted)); return Results.Redirect("/invoices"); }
            catch (InvoiceException) { return Results.Redirect("/demo?result=reset-limit"); }
        }).RequireRateLimiting("demo-reset");
        app.MapPost("/demo/leave", async (HttpContext ctx, IAntiforgery csrf, DemoSessions sessions) =>
        {
            if (!await ValidForm(ctx, csrf)) return Results.BadRequest(new { error = "Invalid form token." }); await sessions.EndAsync(ctx.User, ctx.RequestAborted); await ctx.SignOutAsync(DemoOptions.Scheme); return Results.Redirect("/demo");
        }).RequireRateLimiting("demo-reset");
        app.MapPost("/demo/fixtures", async (HttpContext ctx, IAntiforgery csrf, InvoiceService invoices) =>
        {
            if (!await ValidForm(ctx, csrf)) return Results.BadRequest(new { error = "Invalid form token." });
            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            if (form.Files.Count != 0 || form.Keys.Any(k => k is not ("fixture" or "__RequestVerificationToken"))) return Results.BadRequest(new { error = "Choose one packaged fixture; file uploads are disabled." });
            try { var result = await invoices.ImportFixtureAsync(form["fixture"].ToString(), ctx.RequestAborted); return Results.Redirect($"/invoices/{result.Id}?duplicate={result.Duplicate.ToString().ToLowerInvariant()}"); }
            catch (InvoiceException) { return Results.BadRequest(new { error = "Sample unavailable or demo limit reached. Choose a packaged sample in your active workspace." }); }
        }).RequireRateLimiting("demo-reset");
    }
    private static async Task<bool> ValidForm(HttpContext ctx, IAntiforgery csrf)
    {
        try { await csrf.ValidateRequestAsync(ctx); return true; } catch (AntiforgeryValidationException) { return false; }
    }
    private static Task SignIn(HttpContext ctx, DemoTicket ticket)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim(ClaimTypes.NameIdentifier, ticket.Id.ToString("D")), new Claim(ClaimTypes.Name, "Demo visitor"), new Claim(ClaimTypes.Role, "Operator"),
            new Claim(DemoOptions.SessionClaim, ticket.Id.ToString("D")), new Claim(DemoOptions.WorkspaceClaim, ticket.WorkspaceId.ToString("D")) }, DemoOptions.Scheme));
        return ctx.SignInAsync(DemoOptions.Scheme, principal, new AuthenticationProperties { IsPersistent = false, AllowRefresh = false, ExpiresUtc = new DateTimeOffset(DateTime.SpecifyKind(ticket.ExpiresUtc, DateTimeKind.Utc)) });
    }
}
