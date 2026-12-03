using System.Security.Claims;
using InvoiceDesk.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Accounts;

public static class AccountEndpoints
{
    public static void MapAccounts(this WebApplication app)
    {
        app.MapPost("/account/signin", async (HttpContext ctx, SignInManager<AppUser> signIn, UserManager<AppUser> users, IAntiforgery antiforgery) =>
        {
            if (!await Valid(ctx, antiforgery)) return Results.BadRequest("Invalid form token.");
            var form = await ctx.Request.ReadFormAsync(); var email = form["email"].ToString(); var password = form["password"].ToString();
            var user = email.Length <= 254 ? await users.FindByEmailAsync(email) : null;
            var result = user is not null && user.Enabled && password.Length <= 128
                ? await signIn.PasswordSignInAsync(user, password, false, lockoutOnFailure: true) : SignInResult.Failed;
            return result.Succeeded ? Results.LocalRedirect(LocalReturn(form["returnUrl"])) : Results.LocalRedirect("/account/login?error=1");
        }).AllowAnonymous().RequireRateLimiting("signin");

        app.MapPost("/account/logout", async (HttpContext ctx, UserManager<AppUser> users, IAntiforgery antiforgery) =>
        {
            if (!await Valid(ctx, antiforgery)) return Results.BadRequest("Invalid form token.");
            var user = await users.GetUserAsync(ctx.User);
            if (user is not null) await users.UpdateSecurityStampAsync(user); // Also revoke existing interactive circuits/sessions.
            await ctx.SignOutAsync(IdentityConstants.ApplicationScheme);
            return Results.LocalRedirect("/account/login");
        }).RequireAuthorization();

        app.MapPost("/account/changepassword", async (HttpContext ctx, UserManager<AppUser> users, SignInManager<AppUser> signIn, IAntiforgery antiforgery) =>
        {
            if (!await Valid(ctx, antiforgery)) return Results.BadRequest("Invalid form token.");
            var user = await users.GetUserAsync(ctx.User); if (user is null || !user.Enabled) return Results.Unauthorized();
            var form = await ctx.Request.ReadFormAsync(); var current = form["currentPassword"].ToString(); var next = form["newPassword"].ToString();
            if (current.Length > 128 || next.Length is < 12 or > 128 || next != form["confirmPassword"].ToString()) return Results.LocalRedirect("/account/password?error=1");
            var changed = await users.ChangePasswordAsync(user, current, next);
            if (!changed.Succeeded) return Results.LocalRedirect("/account/password?error=1");
            await signIn.RefreshSignInAsync(user); // New stamp invalidates other cookies/circuits; this browser receives a fresh ticket.
            return Results.LocalRedirect("/account/password?result=changed");
        }).RequireAuthorization().RequireRateLimiting("signin");

        app.MapPost("/account/members", async (HttpContext ctx, IWorkspaceAccess access, UserManager<AppUser> users, InvoiceDb db, IAntiforgery antiforgery) =>
        {
            if (!await Valid(ctx, antiforgery)) return Results.BadRequest("Invalid form token.");
            var owner = await access.RequireAsync(owner: true); var form = await ctx.Request.ReadFormAsync();
            var email = form["email"].ToString().Trim(); var password = form["password"].ToString();
            if (email.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(email, out _) || password.Length is < 12 or > 128)
                return Results.LocalRedirect("/members?result=failed");
            await using var transaction = await db.Database.BeginTransactionAsync();
            var member = new AppUser { UserName = email, Email = email, EmailConfirmed = true, WorkspaceId = owner.WorkspaceId };
            var created = await users.CreateAsync(member, password);
            if (!created.Succeeded || !(await users.AddToRoleAsync(member, "Operator")).Succeeded) return Results.LocalRedirect("/members?result=failed");
            await transaction.CommitAsync();
            return Results.LocalRedirect("/members?result=created");
        }).RequireAuthorization("Owner");

        app.MapPost("/account/members/toggle", async (HttpContext ctx, IWorkspaceAccess access, UserManager<AppUser> users, InvoiceDb db, IAntiforgery antiforgery) =>
        {
            if (!await Valid(ctx, antiforgery)) return Results.BadRequest("Invalid form token.");
            var owner = await access.RequireAsync(owner: true); var form = await ctx.Request.ReadFormAsync();
            var id = form["id"].ToString();
            var member = await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.WorkspaceId == owner.WorkspaceId);
            if (member is null) return Results.NotFound();
            if (member.Id == owner.Id || await users.IsInRoleAsync(member, "Owner")) return Results.BadRequest("Owner accounts cannot be changed here.");
            if (!bool.TryParse(form["enabled"], out var enabled)) return Results.BadRequest("Choose a valid account state.");
            await using var transaction = await db.Database.BeginTransactionAsync();
            member.Enabled = enabled;
            var result = await users.UpdateSecurityStampAsync(member);
            if (!result.Succeeded) return Results.LocalRedirect("/members?result=failed");
            await transaction.CommitAsync();
            return Results.LocalRedirect("/members?result=updated");
        }).RequireAuthorization("Owner");
    }
    private static async Task<bool> Valid(HttpContext ctx, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(ctx); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }
    private static string LocalReturn(string? value) => !string.IsNullOrEmpty(value) && value[0] == '/' &&
        (value.Length == 1 || value[1] is not ('/' or '\\')) && !value.Any(char.IsControl) ? value : "/invoices";
}

public record WorkspaceMember(string Id, string Email, bool Enabled, bool IsOwner);
public sealed class MemberService(IDbContextFactory<InvoiceDb> factory, IWorkspaceAccess access)
{
    public async Task<List<WorkspaceMember>> ListAsync()
    {
        var owner = await access.RequireAsync(owner: true);
        await using var db = await factory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().Where(u => u.WorkspaceId == owner.WorkspaceId).OrderBy(u => u.Email)
            .Select(u => new WorkspaceMember(u.Id, u.Email!, u.Enabled,
                db.UserRoles.Any(m => m.UserId == u.Id && db.Roles.Any(r => r.Id == m.RoleId && r.Name == "Owner")))).ToListAsync();
    }
}
