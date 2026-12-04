using System.Security.Claims;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.PublicDemo;

public record DemoTicket(Guid Id, Guid WorkspaceId, DateTime ExpiresUtc);
public sealed class DemoSessions(IDbContextFactory<InvoiceDb> factory, IServiceScopeFactory scopes, DataPaths paths, DemoOptions options, TimeProvider clock)
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private const string Marker = "InvoiceDesk restricted demo v1";
    public DateTime? LastCleanupUtc { get; private set; }
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    public static bool TryIds(ClaimsPrincipal principal, out Guid id, out Guid workspace)
    {
        return Guid.TryParse(principal.FindFirstValue(DemoOptions.SessionClaim), out id) & Guid.TryParse(principal.FindFirstValue(DemoOptions.WorkspaceClaim), out workspace);
    }
    public void CheckDirectory()
    {
        var marker = Path.Combine(paths.Root, ".public-demo");
        if (!options.Enabled)
        {
            if (File.Exists(marker)) throw new InvalidOperationException("This data directory belongs to the public demo. Choose the normal account workspace directory.");
            return;
        }
        if (File.Exists(marker))
        {
            if (File.ReadAllText(marker) != Marker) throw new InvalidOperationException("Unrecognized public demo directory marker.");
        }
        else
        {
            if (File.Exists(paths.Database) || Directory.EnumerateFileSystemEntries(paths.Root).Any(entry => Path.GetFileName(entry) != "keys" || !Directory.Exists(entry) || Directory.EnumerateFileSystemEntries(entry).Any()))
                throw new InvalidOperationException("Public demo requires an empty, separate data directory. Existing databases or files cannot be adopted.");
            File.WriteAllText(marker, Marker);
        }
    }
    public async Task<DemoSession?> FindAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        if (!options.Enabled || principal.Identity?.IsAuthenticated != true || !TryIds(principal, out var id, out var workspace)) return null;
        await using var db = await factory.CreateDbContextAsync(ct); var now = Now;
        return await db.DemoSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.WorkspaceId == workspace && s.Ready && s.ExpiresUtc > now, ct);
    }
    public async Task<WorkspaceUser> RequireAsync(ClaimsPrincipal principal, bool owner, CancellationToken ct)
    {
        var session = await FindAsync(principal, ct) ?? throw new InvoiceException("Demo session expired or reset. Return to the demo start page.");
        if (owner) throw new InvoiceException("Owner settings are unavailable in the public demo.");
        return new(session.Id.ToString("D"), session.WorkspaceId, "Demo visitor", false, "Private demo workspace", true, session.ExpiresUtc);
    }
    public async Task<DemoTicket> StartAsync(CancellationToken ct = default)
    {
        if (!options.Enabled) throw new InvoiceException("Public demo is disabled.");
        await lifecycle.WaitAsync(ct);
        try
        {
            await CleanupCoreAsync(ct);
            DemoSession session;
            await using (var db = await factory.CreateDbContextAsync(ct))
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                if (await db.DemoSessions.CountAsync(ct) >= options.MaxSessions) throw new InvoiceException("The demo is at capacity. Try again after a workspace expires.");
                var workspace = new Workspace { Name = "Private demo workspace" };
                session = new() { WorkspaceId = workspace.Id, ExpiresUtc = Now.AddMinutes(options.SessionMinutes) };
                db.Workspaces.Add(workspace); db.DemoSessions.Add(session); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            }
            try { await SeedAsync(session.WorkspaceId, ct); }
            catch { await DeleteSessionAsync(session.Id, CancellationToken.None); throw; }
            return new(session.Id, session.WorkspaceId, session.ExpiresUtc);
        }
        finally { lifecycle.Release(); }
    }
    private async Task SeedAsync(Guid workspaceId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedAsync(workspaceId, ct);
        await using var db = await factory.CreateDbContextAsync(ct); var now = Now;
        var ready = await db.DemoSessions.Where(s => s.WorkspaceId == workspaceId && s.ExpiresUtc > now).ExecuteUpdateAsync(s => s.SetProperty(x => x.Ready, true), ct);
        if (ready != 1) throw new InvoiceException("Demo initialization expired. Start a new workspace.");
    }
    public async Task<DemoTicket> ResetAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        await lifecycle.WaitAsync(ct);
        try
        {
            var existing = await FindAsync(principal, ct) ?? throw new InvoiceException("Demo session expired. Start a new workspace.");
            await using (var db = await factory.CreateDbContextAsync(ct))
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var session = await db.DemoSessions.SingleAsync(s => s.Id == existing.Id, ct);
                if (session.WorkspaceId != existing.WorkspaceId || session.ExpiresUtc <= Now || session.ResetCount >= DemoOptions.MaxResets) throw new InvoiceException("Demo reset limit reached or session changed. This visit permits three resets without extending expiry.");
                var replacement = new Workspace { Name = "Private demo workspace" }; db.Workspaces.Add(replacement);
                session.WorkspaceId = replacement.Id; session.Ready = false; session.ResetCount++; session.MutationCount = 0;
                await db.SaveChangesAsync(ct); var files = await DeleteWorkspaceAsync(db, existing.WorkspaceId, ct); await tx.CommitAsync(ct); DeleteFiles(files);
                existing.WorkspaceId = replacement.Id;
            }
            try { await SeedAsync(existing.WorkspaceId, ct); }
            catch { await DeleteSessionAsync(existing.Id, CancellationToken.None); throw; }
            return new(existing.Id, existing.WorkspaceId, existing.ExpiresUtc);
        }
        finally { lifecycle.Release(); }
    }
    public async Task EndAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        await lifecycle.WaitAsync(ct);
        try { if (await FindAsync(principal, ct) is DemoSession session) await DeleteSessionAsync(session.Id, ct); }
        finally { lifecycle.Release(); }
    }
    public async Task CleanupAsync(CancellationToken ct = default)
    {
        await lifecycle.WaitAsync(ct); try { await CleanupCoreAsync(ct); } finally { lifecycle.Release(); }
    }
    private async Task CleanupCoreAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct); var now = Now;
        foreach (var id in await db.DemoSessions.Where(s => s.ExpiresUtc <= now).Select(s => s.Id).ToListAsync(ct)) await DeleteSessionAsync(id, ct);
        // A crash between file creation and transaction commit must not leave permanent orphans.
        if (Directory.Exists(paths.Documents))
        {
            var referenced = (await db.Invoices.Select(i => i.StoredKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(paths.Documents))
                if (!referenced.Contains(Path.GetFileName(file)) && File.GetLastWriteTimeUtc(file) < now.AddMinutes(-2)) File.Delete(file);
        }
        LastCleanupUtc = Now;
    }
    private async Task DeleteSessionAsync(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await db.DemoSessions.SingleOrDefaultAsync(s => s.Id == id, ct); if (session is null) return;
        db.DemoSessions.Remove(session); await db.SaveChangesAsync(ct); var files = await DeleteWorkspaceAsync(db, session.WorkspaceId, ct); await tx.CommitAsync(ct); DeleteFiles(files);
    }
    private async Task<List<string>> DeleteWorkspaceAsync(InvoiceDb db, Guid workspaceId, CancellationToken ct)
    {
        // Called only for a workspace owned by the session row just removed/replaced in this transaction.
        var invoices = db.Invoices.Where(i => i.WorkspaceId == workspaceId);
        var revisions = db.Revisions.Where(r => invoices.Any(i => i.Id == r.InvoiceId));
        var files = await invoices.Select(i => i.StoredKey).ToListAsync(ct);
        await db.DeliveryAttempts.Where(a => db.Deliveries.Any(d => d.Id == a.DeliveryId && invoices.Any(i => i.Id == d.InvoiceId))).ExecuteDeleteAsync(ct);
        await db.Deliveries.Where(d => invoices.Any(i => i.Id == d.InvoiceId)).ExecuteDeleteAsync(ct);
        await db.Destinations.Where(d => d.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.BusinessReviews.Where(s => revisions.Any(r => r.Id == s.RevisionId)).ExecuteDeleteAsync(ct);
        await db.Exports.Where(s => revisions.Any(r => r.Id == s.RevisionId)).ExecuteDeleteAsync(ct);
        await db.Attempts.Where(a => db.Jobs.Any(j => j.Id == a.JobId && invoices.Any(i => i.Id == j.InvoiceId))).ExecuteDeleteAsync(ct);
        await db.Jobs.Where(j => invoices.Any(i => i.Id == j.InvoiceId)).ExecuteDeleteAsync(ct);
        await db.Activity.Where(a => invoices.Any(i => i.Id == a.InvoiceId)).ExecuteDeleteAsync(ct);
        await db.Lines.Where(l => revisions.Any(r => r.Id == l.RevisionId)).ExecuteDeleteAsync(ct);
        await revisions.ExecuteDeleteAsync(ct); await invoices.ExecuteDeleteAsync(ct);
        await db.PurchaseOrderEvents.Where(e => db.PurchaseOrders.Any(p => p.Id == e.PurchaseOrderId && p.WorkspaceId == workspaceId)).ExecuteDeleteAsync(ct);
        await db.PurchaseOrderLines.Where(l => db.PurchaseOrders.Any(p => p.Id == l.PurchaseOrderId && p.WorkspaceId == workspaceId)).ExecuteDeleteAsync(ct);
        await db.PurchaseOrders.Where(p => p.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.Workspaces.Where(w => w.Id == workspaceId).ExecuteDeleteAsync(ct);
        return files;
    }
    private void DeleteFiles(List<string> files)
    {
        foreach (var key in files)
            if (key == Path.GetFileName(key))
                try { File.Delete(Path.Combine(paths.Documents, key)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Periodic orphan reconciliation retries after commit. */ }
    }
}
public sealed class DemoCleanupWorker(DemoSessions sessions, ILogger<DemoCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await sessions.CleanupAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Demo cleanup failed; readiness will report stale cleanup. No document contents were logged."); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
