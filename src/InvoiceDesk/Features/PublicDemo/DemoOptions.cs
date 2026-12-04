using System.Net;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Features.PublicDemo;

public sealed class DemoOptions
{
    public bool Enabled { get; set; }
    public int SessionMinutes { get; set; } = 30;
    public int MaxSessions { get; set; } = 30;
    public const int MaxInvoices = 8, MaxRevisions = 6, MaxLines = 20, MaxMutations = 120, MaxResets = 3;
    public const string Scheme = "InvoiceDesk.PublicDemo", SessionClaim = "demo_session", WorkspaceClaim = "demo_workspace";
    public void BlockExternal()
    {
        if (Enabled) throw new InvoiceException("External integrations are unavailable in the public demo.");
    }
    public void CheckDraft(Draft d)
    {
        if (!Enabled) return;
        if (d.SupplierName.Length > 200 || d.SupplierEmail.Length > 254 || d.InvoiceNumber.Length > 100 || d.Currency.Length > 3 || d.ExceptionReason.Length > 500 ||
            d.Lines.Count > MaxLines || d.Lines.Any(l => l.Description.Length > 500))
            throw new InvoiceException("Demo storage limit: supplier 200, email 254, invoice number 100, currency 3, reason/description 500 characters, and 20 lines.");
    }
    public async Task MutationAsync(InvoiceDb db, WorkspaceUser user, TimeProvider clock, CancellationToken ct)
    {
        if (!Enabled) return;
        var now = clock.GetUtcNow().UtcDateTime;
        var updated = await db.DemoSessions.Where(s => s.WorkspaceId == user.WorkspaceId && s.Ready && s.ExpiresUtc > now && s.MutationCount < MaxMutations)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.MutationCount, x => x.MutationCount + 1), ct);
        if (updated != 1) throw new InvoiceException("Demo session expired or its 120-change limit was reached. Return to the demo start page.");
    }
    public void Validate(IConfiguration config, IHostEnvironment environment, bool createWorkspace)
    {
        if (SessionMinutes is < 5 or > 60 || MaxSessions is < 1 or > 100) throw new InvalidOperationException("Demo lifetime must be 5–60 minutes and capacity 1–100 sessions.");
        var live = config.GetValue<bool>("InvoiceDesk:Extraction:LiveEnabled");
        var key = config["InvoiceDesk:Extraction:ApiKey"];
        if (!Enabled) return;
        var hosts = config["AllowedHosts"]?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        if (hosts.Length == 0 || hosts.Any(h => h.Contains('*'))) throw new InvalidOperationException("Public demo requires explicit AllowedHosts.");
        if (!environment.IsProduction() || createWorkspace || live || !string.IsNullOrWhiteSpace(key) ||
            config.GetSection("InvoiceDesk:Webhooks:SigningKeys").GetChildren().Any() || config.GetSection("InvoiceDesk:Webhooks:AllowedHosts").GetChildren().Any() ||
            config.GetValue<bool>("InvoiceDesk:Webhooks:AllowComposeReceiver") || !string.IsNullOrWhiteSpace(config["InvoiceDesk:ReceiverToken"]) ||
            !string.IsNullOrWhiteSpace(config["InvoiceDesk:Bootstrap:OwnerEmail"]) || !string.IsNullOrWhiteSpace(config["InvoiceDesk:Bootstrap:OwnerPassword"]))
            throw new InvalidOperationException("Public demo requires Production, a separate data directory, no account bootstrap, no provider credentials and no webhook configuration.");
    }
}
