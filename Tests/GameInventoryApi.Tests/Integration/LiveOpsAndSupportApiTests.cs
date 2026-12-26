using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.Integration;

/// <summary>
/// API Integration tests for Ranking (F-15), Quests &amp; Events (F-16), and Support/Analytics (F-17).
/// Verifies rejected inputs (400/404) and missing permissions (401/403).
/// </summary>
public class LiveOpsAndSupportApiTests
{
    [Fact] // TC-179 [Integration | F-15 | exception or permission]
    public async Task TC179_RankingMe_PlayerWithoutProfile_Returns404NotFound()
    {
        using var host = new BackendTestServerFactory();
        var ghostId = ObjectId.GenerateNewId().ToString();
        using var client = host.CreateAuthenticatedClient(ghostId, "ghost_player", "Player");

        var res = await client.GetAsync("/api/Ranking/me");

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact] // TC-180 [Integration | F-15 | exception or permission]
    public async Task TC180_RankingMe_AnonymousCaller_Returns401Unauthorized()
    {
        using var host = new BackendTestServerFactory();

        var res = await host.Client.GetAsync("/api/Ranking/me");

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact] // TC-187 [Integration | F-16 | exception or permission]
    public async Task TC187_EventsLogin7Claim_OutOfRangeDay8OrLockedDay2_Returns400BadRequest()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("event_player");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var day8Res = await client.PostAsync("/api/events/login7/claim/8", null);
        var day2Res = await client.PostAsync("/api/events/login7/claim/2", null);

        Assert.Equal(HttpStatusCode.BadRequest, day8Res.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, day2Res.StatusCode);
    }

    [Fact] // TC-188 [Integration | F-16 | exception or permission]
    public async Task TC188_EventsAdminDeactivate_PlayerRoleBlockedWith403Forbidden()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("player_no_event_manage");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsync("/api/events/admin/login7/deactivate", null);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact] // TC-195 [Integration | F-17 | exception or permission]
    public async Task TC195_SupportTicketCreate_BlankSubjectAndDescription_Returns400BadRequest()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("ticket_bad_input");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsJsonAsync("/api/support/tickets", new
        {
            category = "BUG",
            subject = "   ",
            description = ""
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact] // TC-196 [Integration | F-17 | exception or permission]
    public async Task TC196_SupportAndAnalyticsAdminEndpoints_PlayerRoleBlockedWith403Forbidden()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("player_no_admin_ops");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var ticketAdminRes = await client.GetAsync("/api/support/tickets/admin");
        var analyticsRes = await client.GetAsync("/api/Analytics/balance");

        Assert.Equal(HttpStatusCode.Forbidden, ticketAdminRes.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, analyticsRes.StatusCode);
    }

    [Fact] // TC-228 [Integration | F-18 | exception or permission: Invalid Maintenance Schedule & MaxHP Without Rationale]
    public async Task TC228_MaintenanceAndBalanceDraft_InvalidScheduleEndOrMaxHpWithoutRationale_Returns400()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_maint_val", "Admin");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        // 1. ScheduledEndUtc <= ScheduledStartUtc must be rejected (400)
        var startUtc = DateTime.UtcNow.AddMinutes(30);
        var badSchedule = await adminClient.PostAsJsonAsync("/api/admin/maintenance/schedule", new ScheduleMaintenanceDto
        {
            Title = "Bad Window",
            ScheduledStartUtc = startUtc,
            ScheduledEndUtc = startUtc.AddMinutes(-10),
            BroadcastAdvanceNotice = false
        });
        Assert.Equal(HttpStatusCode.BadRequest, badSchedule.StatusCode);

        // 2. Balance draft modifying MaxHP without Rationale must be rejected (400)
        var badDraft = await adminClient.PostAsJsonAsync("/api/Analytics/balance/drafts/items", new UpsertBalanceDraftItemDto
        {
            EntityType = "UNIT",
            EntityId = 1,
            Grade = 1,
            ProposedStats = new BalanceStatSnapshot { MaxHP = 9, Speed = 135, MaxSkillPoint = 3 },
            Rationale = ""
        });
        Assert.Equal(HttpStatusCode.BadRequest, badDraft.StatusCode);
    }

    [Fact] // TC-229 [Integration | F-18 | exception or permission: RBAC Guards on Maintenance & Balance Drafts]
    public async Task TC229_MaintenanceAndBalanceDraft_Anonymous401AndPlayer403Blocked()
    {
        using var host = new BackendTestServerFactory();
        var loginRes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_maint_rbac"));
        var auth = await loginRes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        using var playerClient = host.Server.CreateClient();
        playerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);

        // Anonymous receives 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/admin/maintenance/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/Analytics/balance/drafts/active")).StatusCode);

        // Google Player receives 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await playerClient.GetAsync("/api/admin/maintenance/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await playerClient.PostAsJsonAsync("/api/admin/maintenance/schedule", new ScheduleMaintenanceDto
        {
            Title = "Player Hack",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(10)
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await playerClient.GetAsync("/api/Analytics/balance/drafts/active")).StatusCode);
    }

    [Fact] // TC-238 [Integration | F-16 | Story Match Blocked During Maintenance (503) & Locked Scene Rejected (400)]
    public async Task TC238_StoryMatch_BlockedWith503DuringMaintenanceAndRejectsLockedScene400()
    {
        using var host = new BackendTestServerFactory();
        var loginRes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_story_player"));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var auth = await loginRes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        using var playerClient = host.Server.CreateClient();
        playerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);

        // 1. Selecting locked Chapter 1 Scene 5 while player is at Chapter 0 Scene 0 -> 400 Bad Request
        var lockedRes = await playerClient.PostAsJsonAsync("/api/Story/match/select", new { chapterId = 1, sceneId = 5 });
        Assert.Equal(HttpStatusCode.BadRequest, lockedRes.StatusCode);

        // 2. Advance player to Battle scene (0.1) and enable maintenance MatchmakingBlocked -> 503 maintenance_active
        await host.StoryProgresses.CreateAsync(new StoryProgress { PlayerId = auth.PlayerId, ChapterId = 0, SceneId = 1, IsCompleted = false });
        host.ServerState.MatchmakingBlocked = true;

        var maintMatchRes = await playerClient.PostAsync("/api/Story/match", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, maintMatchRes.StatusCode);
        Assert.Contains("maintenance_active", await maintMatchRes.Content.ReadAsStringAsync());
    }

    [Fact] // TC-240 [Integration | F-17 | Mailbox Maintenance Gem Claim API (Google Player Idempotent + Guards)]
    public async Task TC240_MailboxMaintenanceClaim_GooglePlayerCreditsOnceIdempotentlyAndBlocksInvalidOrStaff()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_mail_guard", "Admin");

        // Two players log in via Google Auth
        var p1Auth = await (await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_mail_p1")))
            .Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);
        var p2Auth = await (await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_mail_p2")))
            .Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        var p1Before = (await host.Profiles.GetByFilterAsync(p => p.PlayerId == p1Auth!.PlayerId))!.Gems;

        // Seed maintenance reward mail for Player 1 (+250 Gems)
        var mail = new GameNotification
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PlayerId = p1Auth!.PlayerId,
            Type = "Maintenance",
            Title = "Maintenance Compensation",
            Message = "Claim 250 Gems",
            RewardGems = 250,
            IsClaimed = false,
            CreatedAt = DateTime.UtcNow
        };
        await host.GameNotifications.CreateAsync(mail);

        using var p1Client = host.Server.CreateClient();
        p1Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", p1Auth.Token);
        using var p2Client = host.Server.CreateClient();
        p2Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", p2Auth!.Token);
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        // 1. Player 1 claims -> 200 OK & +250 Gems
        var claim1 = await p1Client.PostAsync($"/api/game-notification/{mail.Id}/claim", null);
        Assert.Equal(HttpStatusCode.OK, claim1.StatusCode);
        var json1 = JsonDocument.Parse(await claim1.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(p1Before + 250, json1.GetProperty("gemsBalance").GetInt32());
        Assert.False(json1.GetProperty("alreadyClaimed").GetBoolean());

        // 2. Duplicate claim -> 200 OK with alreadyClaimed=true, balance unchanged
        var claim2 = await p1Client.PostAsync($"/api/game-notification/{mail.Id}/claim", null);
        Assert.Equal(HttpStatusCode.OK, claim2.StatusCode);
        var json2 = JsonDocument.Parse(await claim2.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(p1Before + 250, json2.GetProperty("gemsBalance").GetInt32());
        Assert.True(json2.GetProperty("alreadyClaimed").GetBoolean());

        // 3. Player 2 cannot claim Player 1's mail -> 404 Not Found
        Assert.Equal(HttpStatusCode.NotFound, (await p2Client.PostAsync($"/api/game-notification/{mail.Id}/claim", null)).StatusCode);

        // 4. Staff (Admin) role blocked from Player-only claim endpoint -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await adminClient.PostAsync($"/api/game-notification/{mail.Id}/claim", null)).StatusCode);
    }
}
