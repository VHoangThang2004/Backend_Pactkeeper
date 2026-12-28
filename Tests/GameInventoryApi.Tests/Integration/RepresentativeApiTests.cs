using System.Net;
using System.Net.Http.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Integration;

/// <summary>The unit a player chooses in their profile stands for them on the match found screen.</summary>
public class RepresentativeApiTests
{
    [Fact]
    public async Task ChosenUnit_MustBeOwned_AndIsShownWhenAMatchIsFound()
    {
        using var host = new BackendTestServerFactory();
        var (me, profile) = host.SeedPlayer("Varek", rating: 239, level: 12);
        var (other, otherProfile) = host.SeedPlayer("Ironjaw", rating: 251, level: 17);
        profile.OwnedUnits = [new OwnedUnit { UnitDefinitionUId = 2 }, new OwnedUnit { UnitDefinitionUId = 4 }];
        otherProfile.OwnedUnits = [new OwnedUnit { UnitDefinitionUId = 7 }];
        await host.Profiles.UpdateAsync(profile.Id, profile);
        await host.Profiles.UpdateAsync(otherProfile.Id, otherProfile);
        host.MatchSessionsMock.Setup(m => m.GetActiveMatchByPlayerIdAsync(me.Id))
            .ReturnsAsync(new MatchSession { MatchId = "m1", Player1Id = other.Id, Player2Id = me.Id, Mode = "ranked" });
        using var client = host.CreateAuthenticatedClient(me.Id, me.Username, "Player");
        async Task<MatchSessionJoinInfoDto> Found() => (await client.GetFromJsonAsync<MatchSessionJoinInfoDto>("/api/match/current"))!;

        // Nothing chosen yet: the first owned unit
        Assert.Equal(new MatchPlayerDto(me.Id, 12, 239, 2), (await Found()).Player2);

        var notOwned = await client.PatchAsJsonAsync("/api/playerprofile/representative", new UpdateRepresentativeDto(7));
        Assert.Equal(HttpStatusCode.BadRequest, notOwned.StatusCode);
        var owned = await client.PatchAsJsonAsync("/api/playerprofile/representative", new UpdateRepresentativeDto(4));
        Assert.Equal(HttpStatusCode.NoContent, owned.StatusCode);

        var found = await Found();
        Assert.Equal(new MatchPlayerDto(me.Id, 12, 239, 4), found.Player2);
        Assert.Equal(new MatchPlayerDto(other.Id, 17, 251, 7), found.Player1);
        Assert.Equal(("Ironjaw", "Varek"), (found.Player1Name, found.Player2Name));
        Assert.Contains("\"shownUnitId\":4", await client.GetStringAsync("/api/playerprofile"));
    }

    [Theory]
    [InlineData(20, HttpStatusCode.NoContent)]
    [InlineData(21, HttpStatusCode.BadRequest)]
    public async Task NewName_HasAtMost20Characters(int length, HttpStatusCode expected)
    {
        using var host = new BackendTestServerFactory();
        var (me, _) = host.SeedPlayer("Varek");
        using var client = host.CreateAuthenticatedClient(me.Id, me.Username, "Player");

        var answer = await client.PatchAsJsonAsync("/api/auth/username", new ChangeUsernameDto(new string('a', length)));

        Assert.Equal(expected, answer.StatusCode);
    }
}
