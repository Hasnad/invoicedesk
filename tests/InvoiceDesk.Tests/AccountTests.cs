using System.Net;
using System.Text.RegularExpressions;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Accounts;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InvoiceDesk.Tests;

public sealed class SecurityApp : WebApplicationFactory<Program>
{
    public const string Owner = "owner@invoicedesk.example";
    public const string Password = "Test-only-Aa1!password";
    private readonly string root = Path.Combine(Path.GetTempPath(), "invoicedesk-auth-" + Guid.NewGuid().ToString("N"));
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("InvoiceDesk:DataDirectory", root);
        builder.UseSetting("InvoiceDesk:Bootstrap:OwnerEmail", Owner);
        builder.UseSetting("InvoiceDesk:Bootstrap:OwnerPassword", Password);
        builder.UseSetting("InvoiceDesk:Extraction:LiveEnabled", "false");
        builder.ConfigureLogging(logging => logging.ClearProviders());
    }
    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
    public static string Token(string html) => WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    public static async Task<HttpResponseMessage> Login(HttpClient client, string email = Owner, string password = Password, string returnUrl = "/invoices")
    {
        var html = await client.GetStringAsync("/account/login"); var token = Token(html); Assert.NotEmpty(token);
        return await client.PostAsync("/account/signin", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["email"] = email, ["password"] = password, ["returnUrl"] = returnUrl, ["__RequestVerificationToken"] = token }));
    }
    public async Task AddUser(string email, Guid workspace, string role)
    {
        using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<InvoiceDb>();
        if (!await db.Workspaces.AnyAsync(w => w.Id == workspace)) { db.Workspaces.Add(new Workspace { Id = workspace, Name = "Other workspace" }); await db.SaveChangesAsync(); }
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { Email = email, UserName = email, EmailConfirmed = true, WorkspaceId = workspace };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded); Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
    }
    public async Task<T> AsUser<T>(string email, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = Services.CreateScope(); var sp = scope.ServiceProvider;
        var user = (await sp.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync(email))!;
        var principal = await sp.GetRequiredService<SignInManager<AppUser>>().CreateUserPrincipalAsync(user);
        ((ServerAuthenticationStateProvider)sp.GetRequiredService<AuthenticationStateProvider>()).SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        return await action(sp);
    }
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}

public class AccountTests
{
    [Fact]
    public async Task AnonymousCannotAccessPagesDocumentsExportsSettingsOrMutations()
    {
        await using var app = new SecurityApp(); using var client = app.Browser();
        foreach (var path in new[] { "/", "/invoices", "/activity", "/settings", "/members", "/account/password", "/invoices/" + Guid.NewGuid() })
        { var result = await client.GetAsync(path); Assert.Equal(HttpStatusCode.Redirect, result.StatusCode); Assert.StartsWith("https://localhost/account/login", result.Headers.Location!.ToString()); }
        foreach (var path in new[] { "/documents/" + Guid.NewGuid(), "/exports/" + Guid.NewGuid() + "/1", "/samples/northstar.pdf" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        foreach (var path in new[] { "/account/logout", "/account/changepassword", "/account/members", "/account/members/toggle", "/_blazor/negotiate?negotiateVersion=1" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(path, new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/account/login")).StatusCode);
    }

    [Fact]
    public async Task LoginCookieIsProtectedRedirectIsLocalAndLogoutRequiresAntiforgeryAndRevokesSession()
    {
        await using var app = new SecurityApp(); using var client = app.Browser();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/account/signin", new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = SecurityApp.Owner, ["password"] = SecurityApp.Password }))).StatusCode);
        var login = await SecurityApp.Login(client, returnUrl: "//untrusted.example/"); Assert.Equal("/invoices", login.Headers.Location!.ToString());
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("InvoiceDesk.Session="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase); Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase); Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        var inbox = await client.GetStringAsync("/invoices"); Assert.Contains("Northstar Studio", inbox);
        Assert.True((await client.GetAsync("/invoices")).Headers.CacheControl!.NoStore);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/account/logout", new FormUrlEncodedContent([]))).StatusCode);
        var session = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("InvoiceDesk.Session=")).Split(';')[0];
        var logout = await client.PostAsync("/account/logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = SecurityApp.Token(inbox) }));
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/invoices")).StatusCode);
        using var stale = app.Browser(); stale.DefaultRequestHeaders.Add("Cookie", session);
        Assert.Equal(HttpStatusCode.Redirect, (await stale.GetAsync("/invoices")).StatusCode);
    }

    [Fact]
    public async Task OperatorCannotUseOwnerSettingsMembershipOrLiveCommands()
    {
        await using var app = new SecurityApp(); using var client = app.Browser();
        await app.AddUser("operator@invoicedesk.example", Workspace.LegacyId, "Operator");
        await SecurityApp.Login(client, "operator@invoicedesk.example");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/invoices")).StatusCode);
        foreach (var path in new[] { "/settings", "/members" }) Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/account/members", new FormUrlEncodedContent([]))).StatusCode);
        await app.AsUser("operator@invoicedesk.example", async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>();
            await Assert.ThrowsAsync<InvoiceException>(() => service.UploadAsync(new MemoryStream(), "invoice.pdf", "application/pdf", live: true));
            var existing = (await service.ListAsync()).First(i => i.Revisions.Single().State == "Draft");
            var detail = (await service.GetAsync(existing.Id))!; await service.SaveAsync(existing.Id, Draft.From(detail.Revision), detail.Invoice.Version, false);
            await Assert.ThrowsAsync<InvoiceException>(() => sp.GetRequiredService<MemberService>().ListAsync());
            return true;
        });
    }

    [Fact]
    public async Task TwoRealWorkspacePrincipalsCannotReadOrChangeEachOthersResources()
    {
        await using var app = new SecurityApp(); using var first = app.Browser(); await SecurityApp.Login(first);
        var secondWorkspace = Guid.NewGuid(); const string secondOwner = "other-owner@invoicedesk.example";
        await app.AddUser(secondOwner, secondWorkspace, "Owner");
        using (var scope = app.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<InvoiceDesk.Services.DemoSeeder>().SeedAsync(secondWorkspace);
        var victim = await app.AsUser(SecurityApp.Owner, async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>(); var invoice = (await service.ListAsync()).Single(i => i.Revisions.Single().InvoiceNumber == "NS-2026-104");
            var detail = (await service.GetAsync(invoice.Id))!; var draft = Draft.From(detail.Revision); draft.SupplierName = "PRIVATE WORKSPACE A";
            await service.SaveAsync(invoice.Id, draft, detail.Invoice.Version, true); return (await service.GetAsync(invoice.Id))!;
        });
        using var second = app.Browser(); await SecurityApp.Login(second, secondOwner);
        Assert.DoesNotContain("PRIVATE WORKSPACE A", await second.GetStringAsync("/invoices"));
        Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync($"/documents/{victim.Invoice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync($"/exports/{victim.Invoice.Id}/1")).StatusCode);
        Assert.Contains("Invoice not found", await second.GetStringAsync($"/invoices/{victim.Invoice.Id}"));
        await app.AsUser(secondOwner, async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>();
            Assert.Equal(4, (await service.ListAsync()).Count); Assert.Null(await service.GetAsync(victim.Invoice.Id)); Assert.Null(await service.ExportAsync(victim.Invoice.Id, 1));
            Assert.DoesNotContain(await service.ActivityAsync(), a => a.InvoiceId == victim.Invoice.Id);
            await Assert.ThrowsAsync<InvoiceException>(() => service.SaveAsync(victim.Invoice.Id, RulesTests.Valid(), victim.Invoice.Version, false));
            await Assert.ThrowsAsync<InvoiceException>(() => service.SaveAsync(victim.Invoice.Id, RulesTests.Valid(), victim.Invoice.Version, true));
            await Assert.ThrowsAsync<InvoiceException>(() => service.ReopenAsync(victim.Invoice.Id, victim.Invoice.Version));
            foreach (var retry in new[] { false, true }) await Assert.ThrowsAsync<InvoiceException>(() => sp.GetRequiredService<ExtractionControls>().ChangeAsync(victim.Invoice.Id, victim.Invoice.Version, retry));
            Assert.Single(await sp.GetRequiredService<MemberService>().ListAsync());
            var own = (await service.ListAsync()).Single(i => i.Revisions.Single().InvoiceNumber == "NS-2026-104");
            Assert.Equal(victim.Invoice.FileHash, own.FileHash); Assert.NotEqual(victim.Invoice.Id, own.Id); Assert.NotEqual(victim.Invoice.StoredKey, own.StoredKey);
            return true;
        });
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync($"/documents/{victim.Invoice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync($"/exports/{victim.Invoice.Id}/1")).StatusCode);
    }

    [Fact]
    public async Task PasswordChangeRequiresCurrentPasswordAndTokenAndRevokesOtherSessions()
    {
        await using var app = new SecurityApp(); using var client = app.Browser(); using var other = app.Browser();
        await SecurityApp.Login(client); await SecurityApp.Login(other);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/account/changepassword", new FormUrlEncodedContent([]))).StatusCode);
        async Task<HttpResponseMessage> Change(string current, string replacement)
        {
            var token = SecurityApp.Token(await client.GetStringAsync("/account/password"));
            return await client.PostAsync("/account/changepassword", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["currentPassword"] = current, ["newPassword"] = replacement, ["confirmPassword"] = replacement, ["__RequestVerificationToken"] = token }));
        }
        Assert.Contains("error", (await Change("wrong-password", "New-only-Aa1!password")).Headers.Location!.ToString());
        Assert.Contains("changed", (await Change(SecurityApp.Password, "New-only-Aa1!password")).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/invoices")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await other.GetAsync("/invoices")).StatusCode);
        using var fresh = app.Browser();
        Assert.Contains("error", (await SecurityApp.Login(fresh)).Headers.Location!.ToString());
        Assert.Equal("/invoices", (await SecurityApp.Login(fresh, password: "New-only-Aa1!password")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task RepeatedBadPasswordsLockAccountWithoutRevealingUserDetails()
    {
        await using var app = new SecurityApp(); using var client = app.Browser();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await SecurityApp.Login(client, password: "wrong-password");
            Assert.Equal("/account/login?error=1", response.Headers.Location!.ToString());
        }
        var locked = await SecurityApp.Login(client);
        Assert.Equal("/account/login?error=1", locked.Headers.Location!.ToString());
        using var scope = app.Services.CreateScope();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync(SecurityApp.Owner))!;
        Assert.True(user.LockoutEnd > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task RestartBootstrapPreservesPasswordsAndExistingWorkspaceIdentity()
    {
        await using var app = new SecurityApp(); using var client = app.Browser(); await SecurityApp.Login(client);
        using var scope = app.Services.CreateScope(); var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<InvoiceDb>(); var users = sp.GetRequiredService<UserManager<AppUser>>();
        var before = (await users.FindByEmailAsync(SecurityApp.Owner))!; var stamp = before.SecurityStamp;
        var bootstrap = new AccountBootstrap(db, users, sp.GetRequiredService<RoleManager<IdentityRole>>(),
            new BootstrapOptions { OwnerEmail = SecurityApp.Owner, OwnerPassword = "Changed-but-not-applied-Aa1!" });
        Assert.Equal(Workspace.LegacyId, await bootstrap.RunAsync());
        Assert.Equal(stamp, (await users.FindByEmailAsync(SecurityApp.Owner))!.SecurityStamp);
        Assert.True(await users.CheckPasswordAsync(before, SecurityApp.Password)); Assert.Single(await db.Workspaces.ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => bootstrap.RunAsync(createWorkspace: true));
    }

    [Fact]
    public async Task OperatorCannotRetryPaidJobButCanCancelItIntoManualReview()
    {
        await using var app = new SecurityApp(); using var client = app.Browser(); await SecurityApp.Login(client);
        await app.AddUser("operator@invoicedesk.example", Workspace.LegacyId, "Operator");
        Guid id;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InvoiceDb>(); var invoice = await db.Invoices.FirstAsync(i => i.ExtractionState == "NeedsReview"); id = invoice.Id;
            var job = await db.Jobs.SingleAsync(j => j.InvoiceId == id); job.ProviderKind = "OpenAI"; job.State = invoice.ExtractionState = "Failed";
            job.ExpectedVersion = invoice.Version; await db.SaveChangesAsync();
        }
        await app.AsUser("operator@invoicedesk.example", async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>(); var detail = (await service.GetAsync(id))!;
            var controls = sp.GetRequiredService<ExtractionControls>();
            await Assert.ThrowsAsync<InvoiceException>(() => controls.ChangeAsync(id, detail.Invoice.Version, true));
            await controls.ChangeAsync(id, detail.Invoice.Version, false);
            var manual = (await service.GetAsync(id))!; Assert.Equal("Cancelled", manual.Job!.State);
            Assert.Contains(manual.Activity, a => a.Action == "Extraction cancelled" && a.Actor == "operator@invoicedesk.example");
            return true;
        });
    }

    [Fact]
    public async Task OwnerCanProvisionAndDisableOnlyOperatorsInOwnWorkspace()
    {
        await using var app = new SecurityApp(); using var owner = app.Browser(); await SecurityApp.Login(owner);
        var members = await owner.GetStringAsync("/members");
        var created = await owner.PostAsync("/account/members", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["email"] = "new-operator@invoicedesk.example", ["password"] = SecurityApp.Password, ["__RequestVerificationToken"] = SecurityApp.Token(members) }));
        Assert.Contains("created", created.Headers.Location!.ToString());
        using var op = app.Browser(); var originalLogin = await SecurityApp.Login(op, "new-operator@invoicedesk.example");
        var originalCookie = originalLogin.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("InvoiceDesk.Session=")).Split(';')[0];
        var opData = await app.AsUser("new-operator@invoicedesk.example", async sp => await sp.GetRequiredService<IWorkspaceAccess>().RequireAsync());
        Assert.False(opData.IsOwner); Assert.Equal(Workspace.LegacyId, opData.WorkspaceId);
        members = await owner.GetStringAsync("/members");
        var disabled = await owner.PostAsync("/account/members/toggle", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = opData.Id, ["enabled"] = "false", ["__RequestVerificationToken"] = SecurityApp.Token(members) }));
        Assert.Contains("updated", disabled.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Redirect, (await op.GetAsync("/invoices")).StatusCode);
        await Assert.ThrowsAsync<InvoiceException>(() => app.AsUser("new-operator@invoicedesk.example", async sp => await sp.GetRequiredService<InvoiceService>().ListAsync()));
        var enabled = await owner.PostAsync("/account/members/toggle", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = opData.Id, ["enabled"] = "true", ["__RequestVerificationToken"] = SecurityApp.Token(members) }));
        Assert.Contains("updated", enabled.Headers.Location!.ToString());
        using var oldSession = app.Browser(); oldSession.DefaultRequestHeaders.Add("Cookie", originalCookie);
        Assert.Equal(HttpStatusCode.Redirect, (await oldSession.GetAsync("/invoices")).StatusCode);
        await SecurityApp.Login(op, "new-operator@invoicedesk.example");
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/invoices")).StatusCode);
        var otherWorkspace = Guid.NewGuid(); await app.AddUser("foreign@invoicedesk.example", otherWorkspace, "Operator");
        var foreign = await app.AsUser("foreign@invoicedesk.example", async sp => await sp.GetRequiredService<IWorkspaceAccess>().RequireAsync());
        var denied = await owner.PostAsync("/account/members/toggle", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = foreign.Id, ["enabled"] = "false", ["__RequestVerificationToken"] = SecurityApp.Token(members) }));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }
}
