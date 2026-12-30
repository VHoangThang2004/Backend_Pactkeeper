using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GameInventoryApi.Controllers;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Integration;

/// <summary>A game server uses the token of its own match instead of an account.</summary>
public class MatchServerTokenTests
{
    private static readonly JwtSettings Settings = new()
    {
        SecretKey = BackendTestServerFactory.TestJwtSecret,
        Issuer = BackendTestServerFactory.TestJwtIssuer,
        Audience = BackendTestServerFactory.TestJwtAudience
    };

    private static HttpClient ServerFor(BackendTestServerFactory host, MatchSession match)
    {
        host.MatchSessionsMock.Setup(m => m.GetByMatchIdAsync(match.MatchId)).ReturnsAsync(match);
        host.MatchSessionsMock.Setup(m => m.RecordHeartbeatAsync(match.MatchId, It.IsAny<string>())).ReturnsAsync(true);
        var client = host.Server.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", MatchServerToken.Create(match, Settings));
        return client;
    }

    private static async Task<HttpStatusCode> Beat(HttpClient server, string matchId) =>
        (await server.PostAsJsonAsync($"/api/match/{matchId}/heartbeat", new HeartbeatDto("test"))).StatusCode;

    [Fact]
    public async Task TwoServersAtOnce_BothKeepWorking_AndCanNotTouchEachOther()
    {
        using var host = new BackendTestServerFactory();
        using var a = ServerFor(host, new MatchSession { MatchId = "m1", Mode = "pvp" });
        using var b = ServerFor(host, new MatchSession { MatchId = "m10", Mode = "pvp" });

        Assert.Equal(HttpStatusCode.OK, await Beat(a, "m1"));
        Assert.Equal(HttpStatusCode.OK, await Beat(b, "m10"));
        Assert.Equal(HttpStatusCode.OK, await Beat(a, "m1"));

        Assert.Equal(HttpStatusCode.Unauthorized, await Beat(a, "m10"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Beat(b, "m1"));
    }

    [Fact]
    public async Task OwnMatch_LoadoutsAndPlayerCheckWork()
    {
        using var host = new BackendTestServerFactory();
        var (p1, _) = host.SeedPlayer("Varek");
        var (p2, _) = host.SeedPlayer("Ironjaw");
        using var server = ServerFor(host, new MatchSession { MatchId = "m1", Mode = "pvp", Player1Id = p1.Id, Player2Id = p2.Id });

        Assert.Equal(HttpStatusCode.OK, (await server.GetAsync("/api/match/m1/loadouts")).StatusCode);

        var playerToken = BackendTestServerFactory.GenerateJwt(p1.Id, p1.Username, "Player");
        var verify = await server.PostAsJsonAsync("/api/match/m1/verify-player", new VerifyPlayerRequestDto(playerToken));
        Assert.Equal(p1.Id, (await verify.Content.ReadFromJsonAsync<VerifyPlayerResponseDto>())!.PlayerId);
    }

    [Fact]
    public async Task OtherServerPages_AreClosed()
    {
        using var host = new BackendTestServerFactory();
        using var server = ServerFor(host, new MatchSession { MatchId = "m1", Mode = "pvp" });

        var auditLog = await server.PostAsJsonAsync("/api/admin/audit-logs", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, auditLog.StatusCode);
    }

    [Fact]
    public async Task StoryBattle_OnlyItsOwnPlayerAndScene()
    {
        using var host = new BackendTestServerFactory();
        var (p1, _) = host.SeedPlayer("Varek");
        var (other, _) = host.SeedPlayer("Ironjaw");
        using var story = ServerFor(host, new MatchSession
            { MatchId = "s1", Mode = "story", Player1Id = p1.Id, Player2Id = "AI", ChapterId = 0, SceneId = 1 });
        using var pvp = ServerFor(host, new MatchSession { MatchId = "m1", Mode = "pvp", Player1Id = p1.Id, Player2Id = other.Id });

        async Task<HttpStatusCode> Complete(HttpClient server, string playerId, int chapter, int scene) =>
            (await server.PostAsJsonAsync("/api/story/progress/battle-complete",
                new BattleCompleteDto(playerId, chapter, scene))).StatusCode;

        // Own battle passes the token check (what the story service answers afterwards is not this test's business)
        var own = await Complete(story, p1.Id, 0, 1);
        Assert.NotEqual(HttpStatusCode.Forbidden, own);
        Assert.NotEqual(HttpStatusCode.Unauthorized, own);

        Assert.Equal(HttpStatusCode.Forbidden, await Complete(story, other.Id, 0, 1));
        Assert.Equal(HttpStatusCode.Forbidden, await Complete(story, p1.Id, 0, 2));
        Assert.Equal(HttpStatusCode.Forbidden, await Complete(pvp, p1.Id, 0, 1));
    }

    [Fact]
    public async Task OldServerAccount_StillWorks_UntilItIsDisabled()
    {
        using var host = new BackendTestServerFactory();
        using var _ = ServerFor(host, new MatchSession { MatchId = "m1", Mode = "pvp" });
        using var account = host.CreateAuthenticatedClient(host.SeedStaff("game_server", "Server").Id, "game_server", "Server");

        Assert.Equal(HttpStatusCode.OK, await Beat(account, "m1"));
    }
}
