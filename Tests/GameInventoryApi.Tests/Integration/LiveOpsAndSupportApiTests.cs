using System.Net;
using System.Net.Http.Json;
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
}
