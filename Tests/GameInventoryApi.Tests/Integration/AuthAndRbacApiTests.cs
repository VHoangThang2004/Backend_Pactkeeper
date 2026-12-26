using System.Net;
using System.Net.Http.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Tests.Infrastructure;

namespace GameInventoryApi.Tests.Integration;

/// <summary>
/// API Integration tests for Authentication, RBAC Authorization (F-10) and Player Profile/Loadout (F-11).
/// Every test issues real HTTP requests through ASP.NET Core Routing -> JWT Auth -> RBAC Handler -> Controller -> Service.
/// </summary>
public class AuthAndRbacApiTests
{
    [Fact] // TC-139 [Integration | F-10 | exception or permission]
    public async Task TC139_AuthLogin_EmptyOrWrongCredentials_Returns401Unauthorized()
    {
        using var host = new BackendTestServerFactory();
        host.SeedStaff("admin_int", "Admin", "CorrectPass@1");

        var emptyRes = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("", ""));
        var wrongRes = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("admin_int", "WrongPass@999"));

        Assert.Equal(HttpStatusCode.Unauthorized, emptyRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongRes.StatusCode);
    }

    [Fact] // TC-140 [Integration | F-10 | exception or permission]
    public async Task TC140_AdminAccountsEndpoint_AnonymousGets401AndModeratorGets403()
    {
        using var host = new BackendTestServerFactory();
        var mod = host.SeedStaff("mod_int", "Moderator");

        var anonRes = await host.Client.GetAsync("/api/admin/accounts");
        using var modClient = host.CreateAuthenticatedClient(mod.Id, mod.Username, mod.Role);
        var modRes = await modClient.GetAsync("/api/admin/accounts");

        Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, modRes.StatusCode);
    }

    [Fact] // TC-146 [Integration | F-11 | exception or permission]
    public async Task TC146_TeamLoadout_UnownedUnitId_Returns400BadRequest()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("player_loadout_bad");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PutAsJsonAsync("/api/TeamLoadout", new SaveLoadoutDto([1, 999]));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("999", body);
    }

    [Fact] // TC-147 [Integration | F-11 | exception or permission]
    public async Task TC147_TeamLoadout_AdminRoleCannotAccessPlayerEndpoint_Returns403Forbidden()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_no_loadout", "Admin");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        var res = await adminClient.PutAsJsonAsync("/api/TeamLoadout", new SaveLoadoutDto([1, 2]));

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact] // TC-212 [Integration | F-10 | Moderator Role RBAC Isolation]
    public async Task TC212_ModeratorRbacMatrix_AllowedGameOps200AndBlockedAdminTechOpsPayments403()
    {
        using var host = new BackendTestServerFactory();
        var mod = host.SeedStaff("moderator_qa", "Moderator");
        using var modClient = host.CreateAuthenticatedClient(mod.Id, mod.Username, "Moderator");

        // Moderator ALLOWED routes (Game Ops: Balance, Quests, Online Presence)
        string[] allowedPaths =
        [
            "/api/Analytics/balance",
            "/api/rewardrule",
            "/api/rewardrule/stats",
            "/api/admin/online-players"
        ];
        foreach (var path in allowedPaths)
        {
            Assert.Equal(HttpStatusCode.OK, (await modClient.GetAsync(path)).StatusCode);
        }

        // Moderator BLOCKED routes (Admin Security, Tech Diagnostics, System Config, Killswitch, Payments)
        string[] blockedPaths =
        [
            "/api/admin/accounts",
            "/api/admin/roles",
            "/api/admin/audit-logs",
            "/api/admin/login-history",
            "/api/admin/diagnostics/summary",
            "/api/admin/system-state",
            "/api/admin/system-config",
            "/api/Payment/admin/orders"
        ];
        foreach (var path in blockedPaths)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await modClient.GetAsync(path)).StatusCode);
        }
    }

    [Fact] // TC-213 [Integration | F-10 | Technical Support Role RBAC Isolation]
    public async Task TC213_TechSupportRbacMatrix_AllowedDiagnosticsSystemSupportPayments200AndBlockedAdminGameOps403()
    {
        using var host = new BackendTestServerFactory();
        var tech = host.SeedStaff("techsupport_qa", "Technical Support");
        using var techClient = host.CreateAuthenticatedClient(tech.Id, tech.Username, "Technical Support");

        // Technical Support ALLOWED routes (Diagnostics, System Config, Killswitch State, Support Desk, Presence)
        string[] allowedPaths =
        [
            "/api/admin/diagnostics/summary",
            "/api/admin/diagnostics/events",
            "/api/admin/system-state",
            "/api/admin/system-config",
            "/api/support/tickets/admin",
            "/api/admin/online-players"
        ];
        foreach (var path in allowedPaths)
        {
            Assert.Equal(HttpStatusCode.OK, (await techClient.GetAsync(path)).StatusCode);
        }

        // Technical Support BLOCKED routes (Admin Security Governance, Balance Analytics, Events, Quests)
        string[] blockedPaths =
        [
            "/api/admin/accounts",
            "/api/admin/roles",
            "/api/admin/audit-logs",
            "/api/admin/login-history",
            "/api/Analytics/balance",
            "/api/events/admin",
            "/api/rewardrule"
        ];
        foreach (var path in blockedPaths)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await techClient.GetAsync(path)).StatusCode);
        }
    }

    [Fact] // TC-232 [Integration | F-10 | Google Auth Negative, Maintenance Block & OAuth Code Guards]
    public async Task TC232_GoogleAuth_NegativeMaintenanceOAuthAndExchangeCodeGuards()
    {
        using var host = new BackendTestServerFactory();

        // 1. Malformed Google ID token rejected with 401
        var badTokenRes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("invalid.google.token"));
        Assert.Equal(HttpStatusCode.Unauthorized, badTokenRes.StatusCode);

        // 2. Maintenance LoginBlocked rejects Google Player login with 401
        host.ServerState.LoginBlocked = true;
        var maintGoogleRes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_maint_blocked"));
        Assert.Equal(HttpStatusCode.Unauthorized, maintGoogleRes.StatusCode);
        host.ServerState.LoginBlocked = false;

        // 3. Exchange-code rejects empty and unknown one-time codes with 401
        var emptyCodeRes = await host.Client.PostAsJsonAsync("/api/Auth/exchange-code", new { code = "" });
        var badCodeRes = await host.Client.PostAsJsonAsync("/api/Auth/exchange-code", new { code = "nonexistent_code_123" });
        Assert.Equal(HttpStatusCode.Unauthorized, emptyCodeRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, badCodeRes.StatusCode);

        // 4. OAuth google-callback cancelled on PC redirects cleanly with error=access_denied
        var cbRes = await host.Client.GetAsync("/api/Auth/google-callback?error=access_denied&state=pc");
        Assert.Equal(HttpStatusCode.Redirect, cbRes.StatusCode);
        Assert.Contains("error=access_denied", cbRes.Headers.Location?.ToString() ?? string.Empty);
    }

    [Fact] // TC-233 [Integration | F-10 | Client Version Gate 426 Upgrade Required]
    public async Task TC233_ClientVersionGate_OutdatedGooglePlayerGets426WhileStaffAndSystemBypass()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_ver", "Admin");

        // Player logs in via Google Auth
        var loginRes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_ver_player"));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var auth = await loginRes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        // Player sends outdated X-Client-Version (0.850 < MinSupportedVersion 0.900) on gameplay endpoint -> 426 Upgrade Required
        using var outdatedReq = new HttpRequestMessage(HttpMethod.Get, "/api/PlayerProfile");
        outdatedReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", auth!.Token);
        outdatedReq.Headers.Add("X-Client-Version", "0.850");
        var res426 = await host.Client.SendAsync(outdatedReq);
        Assert.Equal(HttpStatusCode.UpgradeRequired, res426.StatusCode);
        Assert.Contains("client_update_required", await res426.Content.ReadAsStringAsync());

        // Bypass 1: /api/System/version stays 200 even with outdated X-Client-Version
        using var sysReq = new HttpRequestMessage(HttpMethod.Get, "/api/System/version");
        sysReq.Headers.Add("X-Client-Version", "0.850");
        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(sysReq)).StatusCode);

        // Bypass 2: Staff role (Admin) bypasses 426 version gate
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");
        using var staffReq = new HttpRequestMessage(HttpMethod.Get, "/api/Analytics/balance");
        staffReq.Headers.Add("X-Client-Version", "0.850");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.SendAsync(staffReq)).StatusCode);
    }
}
