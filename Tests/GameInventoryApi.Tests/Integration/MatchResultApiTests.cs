using System.Net;
using System.Net.Http.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Integration;

/// <summary>The game server reports a finished match, then the result screen asks for it.</summary>
public class MatchResultApiTests
{
    [Theory]
    [InlineData("ranked", 80, 20)] // 10 gems for each unit defeated and each unit still standing
    [InlineData("pvp", 80, 20)]
    [InlineData("friendly", 0, 0)]
    public async Task FinishedMatch_AnswerHasNamesAndTheGemsThatWerePaid(string mode, int gems1, int gems2)
    {
        using var host = new BackendTestServerFactory();
        var (user1, _) = host.SeedPlayer("Varek", gems: 100);
        var (user2, _) = host.SeedPlayer("Ironjaw", gems: 100);
        var match = new MatchSession { MatchId = "m1", Player1Id = user1.Id, Player2Id = user2.Id, Mode = mode, Status = "active" };
        host.MatchSessionsMock.Setup(m => m.GetByMatchIdAsync("m1")).ReturnsAsync(match);
        host.MatchSessionsMock.Setup(m => m.TryClaimForFinishAsync("m1")).ReturnsAsync(match);

        using var server = host.CreateAuthenticatedClient(host.SeedStaff("game_server", "Server").Id, "game_server", "Server");
        var report = await server.PatchAsJsonAsync("/api/match/m1/status", new MatchStatusUpdateDto("completed", new MatchResultData
        {
            WinnerId = user1.Id,
            TotalInstants = 64,
            AfterMatchTeamData =
            [
                new AfterMatchPlayerData { PlayerId = user1.Id, UnitsAlive = 3, TotalUnits = 5 },
                new AfterMatchPlayerData { PlayerId = user2.Id, UnitsAlive = 0, TotalUnits = 5 }
            ]
        }));
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);

        using var player = host.CreateAuthenticatedClient(user1.Id, user1.Username, "Player");
        var answer = await player.GetFromJsonAsync<MatchHistoryDto>("/api/match/history/m1");

        Assert.Equal("Varek", answer!.Player1Name);
        Assert.Equal("Ironjaw", answer.Player2Name);
        Assert.Equal(gems1, answer.Result!.Player1GemsGained);
        Assert.Equal(gems2, answer.Result.Player2GemsGained);
        Assert.Equal(100 + gems1, (await host.Profiles.GetByFilterAsync(p => p.PlayerId == user1.Id))!.Gems);
        Assert.Equal(100 + gems2, (await host.Profiles.GetByFilterAsync(p => p.PlayerId == user2.Id))!.Gems);
    }
}
