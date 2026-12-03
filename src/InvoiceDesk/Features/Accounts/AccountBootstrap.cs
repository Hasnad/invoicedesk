using InvoiceDesk.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.Accounts;

public sealed class BootstrapOptions
{
    public string OwnerEmail { get; set; } = "";
    public string OwnerPassword { get; set; } = "";
    public string WorkspaceName { get; set; } = "Local workspace";
}

// Identity managers are confined to short HTTP/startup scopes, never Blazor circuits.
public sealed class AccountBootstrap(InvoiceDb db, UserManager<AppUser> users, RoleManager<IdentityRole> roles, BootstrapOptions options)
{
    public async Task<Guid?> RunAsync(bool createWorkspace = false)
    {
        foreach (var name in new[] { "Owner", "Operator" })
            if (!await roles.RoleExistsAsync(name)) Require(await roles.CreateAsync(new IdentityRole(name)));
        var existing = string.IsNullOrWhiteSpace(options.OwnerEmail) ? null : await users.FindByEmailAsync(options.OwnerEmail);
        if (existing is not null)
        {
            if (createWorkspace) throw new InvalidOperationException("That owner already exists. No workspace or password was changed.");
            return existing.WorkspaceId;
        }
        var hasUsers = await db.Users.AnyAsync();
        if (!createWorkspace && hasUsers) return null; // Environment changes never reset or add accounts on restart.
        if (!System.Net.Mail.MailAddress.TryCreate(options.OwnerEmail, out _) || string.IsNullOrWhiteSpace(options.OwnerPassword))
            throw new InvalidOperationException("Configure InvoiceDesk bootstrap owner email/password. Run tools/local_setup.py and tools/run_local.py, or supply server environment settings.");
        if (options.WorkspaceName.Trim().Length is < 1 or > 100) throw new InvalidOperationException("Use a workspace name of 1–100 characters.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var workspaceId = createWorkspace ? Guid.NewGuid() : Workspace.LegacyId;
        if (createWorkspace) db.Workspaces.Add(new Workspace { Id = workspaceId, Name = options.WorkspaceName.Trim() });
        else (await db.Workspaces.SingleAsync(w => w.Id == workspaceId)).Name = options.WorkspaceName.Trim();
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = options.OwnerEmail.Trim(), Email = options.OwnerEmail.Trim(), WorkspaceId = workspaceId, EmailConfirmed = true };
        Require(await users.CreateAsync(user, options.OwnerPassword)); Require(await users.AddToRoleAsync(user, "Owner"));
        await transaction.CommitAsync();
        return workspaceId;
    }
    private static void Require(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("Owner bootstrap failed. Check unique email and password requirements (12+ characters, uppercase/lowercase, number and symbol). No password was logged.");
    }
}
