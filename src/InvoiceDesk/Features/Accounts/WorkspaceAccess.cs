using System.Security.Claims;
using InvoiceDesk.Features.PublicDemo;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Invoices;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InvoiceDesk.Features.Accounts;

public record WorkspaceUser(string Id, Guid WorkspaceId, string Name, bool IsOwner, string WorkspaceName = "Local workspace", bool IsDemo = false, DateTime? DemoExpiresUtc = null);
public interface IWorkspaceAccess
{
    Task<WorkspaceUser> RequireAsync(bool owner = false, CancellationToken ct = default);
}
public sealed class WorkspaceAccess(AuthenticationStateProvider authentication, IHttpContextAccessor http,
    IDbContextFactory<InvoiceDb> factory, IOptions<IdentityOptions> identity, DemoOptions demo, DemoSessions sessions) : IWorkspaceAccess
{
    public async Task<WorkspaceUser> RequireAsync(bool owner = false, CancellationToken ct = default)
    {
        ClaimsPrincipal principal;
        try { principal = (await authentication.GetAuthenticationStateAsync()).User; }
        catch (InvalidOperationException) when (http.HttpContext is not null) { principal = http.HttpContext.User; }
        if (principal.Identity?.IsAuthenticated != true) throw new InvoiceException("Sign in to access this workspace.");
        if (demo.Enabled) return await sessions.RequireAsync(principal, owner, ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && u.Enabled, ct);
        var stamp = principal.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType);
        if (user is null || user.SecurityStamp != stamp) throw new InvoiceException("Your session changed. Sign in again.");
        var roles = await (from membership in db.UserRoles join role in db.Roles on membership.RoleId equals role.Id
                           where membership.UserId == user.Id select role.Name).ToListAsync(ct);
        var isOwner = roles.Contains("Owner");
        if ((!isOwner && !roles.Contains("Operator")) || (owner && !isOwner)) throw new InvoiceException("Only a workspace owner can perform this action.");
        return new(user.Id, user.WorkspaceId, user.Email ?? "Workspace member", isOwner, await db.Workspaces.Where(w => w.Id == user.WorkspaceId).Select(w => w.Name).SingleAsync(ct));
    }
}

// Used only by startup sample seeding, never registered as request/circuit authorization.
internal sealed class SeedAccess(Guid workspaceId) : IWorkspaceAccess
{
    public Task<WorkspaceUser> RequireAsync(bool owner = false, CancellationToken ct = default) =>
        Task.FromResult(new WorkspaceUser("sample-seeder", workspaceId, "Sample seeder", true));
}

public sealed class WorkspaceAuthenticationState(ILoggerFactory logger, IServiceScopeFactory scopes,
    IOptions<IdentityOptions> options) : RevalidatingServerAuthenticationStateProvider(logger)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromSeconds(30);
    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState state, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetRequiredService<DemoOptions>().Enabled) return await scope.ServiceProvider.GetRequiredService<DemoSessions>().FindAsync(state.User, ct) is not null;
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<InvoiceDb>>();
        await using var db = await factory.CreateDbContextAsync(ct);
        var id = state.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var stamp = state.User.FindFirstValue(options.Value.ClaimsIdentity.SecurityStampClaimType);
        return await db.Users.AnyAsync(u => u.Id == id && u.Enabled && u.SecurityStamp == stamp, ct);
    }
}
