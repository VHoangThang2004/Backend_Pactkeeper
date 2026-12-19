using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-25: RankingService (F-15; BR-16, BR-17)
/// Tests 7 rank tier boundaries (0..600+), rank names, Elo K=32 rating delta clamping, and leaderboard ordering.
/// </summary>
public class FN25_RankingServiceTests
{
    private static RankingService CreateSut(IEnumerable<PlayerProfile>? seed = null)
        => new(new InMemoryMongoRepository<PlayerProfile>(seed));

    [Fact] // UTCID01 [N] -> TC-176
    public void UTCID01_CalculateRankTier_MidBracketRatings_ReturnsExpectedTiers()
    {
        var svc = CreateSut();

        Assert.Equal(0, svc.CalculateRankTier(50));
        Assert.Equal(1, svc.CalculateRankTier(150));
        Assert.Equal(3, svc.CalculateRankTier(350));
        Assert.Equal("Pactkeeper", svc.GetRankName(3));
    }

    [Fact] // UTCID02 [B] -> TC-177
    public void UTCID02_CalculateRankTier_ExactBracketBoundaries_99vs100And599vs600()
    {
        var svc = CreateSut();

        Assert.Equal(0, svc.CalculateRankTier(0));
        Assert.Equal(0, svc.CalculateRankTier(99));
        Assert.Equal(1, svc.CalculateRankTier(100));
        Assert.Equal(5, svc.CalculateRankTier(599));
        Assert.Equal(6, svc.CalculateRankTier(600));
        Assert.Equal("Union", svc.GetRankName(6));
    }

    [Fact] // UTCID03 [A] -> TC-178
    public void UTCID03_CalculateRankTier_NegativeRatingAndInvalidTierIndex_FallbackToBeginner()
    {
        var svc = CreateSut();

        Assert.Equal(0, svc.CalculateRankTier(-50));
        Assert.Equal("Beginner", svc.GetRankName(-1));
        Assert.Equal("Beginner", svc.GetRankName(99));
    }

    [Fact] // UTCID04 [N]
    public void UTCID04_CalculateRatingDelta_EqualRatings_ReturnsGain16Loss13()
    {
        var svc = CreateSut();

        var (gain, loss) = svc.CalculateRatingDelta(300, 300);

        Assert.Equal(16, gain);
        Assert.Equal(13, loss);
    }

    [Fact] // UTCID05 [B]
    public void UTCID05_CalculateRatingDelta_HugeFavoriteWins_ClampsToMinimumGain15Loss12()
    {
        var svc = CreateSut();

        var (gain, loss) = svc.CalculateRatingDelta(1200, 0);

        Assert.Equal(15, gain);
        Assert.Equal(12, loss);
    }

    [Fact] // UTCID06 [B]
    public void UTCID06_CalculateRatingDelta_HugeUnderdogWins_ClampsToMaxWithinK32()
    {
        var svc = CreateSut();

        var (gain, loss) = svc.CalculateRatingDelta(0, 1200);

        Assert.InRange(gain, 15, 35);
        Assert.Equal(32, gain);
        Assert.Equal(26, loss);
    }

    [Fact] // UTCID07 [N]
    public async Task UTCID07_GetLeaderboard_ReturnsPlayersSortedDescendingWithPositions()
    {
        var svc = CreateSut([
            new PlayerProfile { PlayerId = "p1", Username = "Alpha", Rating = 220 },
            new PlayerProfile { PlayerId = "p2", Username = "Beta", Rating = 510 },
            new PlayerProfile { PlayerId = "p3", Username = "Gamma", Rating = 80 }
        ]);

        var board = await svc.GetLeaderboardAsync("p1", limit: 10);

        Assert.Equal(3, board.Items.Count);
        Assert.Equal("Beta", board.Items[0].Username);
        Assert.Equal(1, board.Items[0].Position);
        Assert.Equal("Alpha", board.Items[1].Username);
        Assert.True(board.Items[1].IsCurrentPlayer);
        Assert.Equal(2, board.CurrentPlayer?.Position);
    }

    [Fact] // UTCID08 [B]
    public async Task UTCID08_GetLeaderboard_PlayerOutsideTopLimit_StillPopulatesCurrentPlayerEntry()
    {
        var svc = CreateSut([
            new PlayerProfile { PlayerId = "p1", Username = "Top1", Rating = 650 },
            new PlayerProfile { PlayerId = "p2", Username = "Top2", Rating = 450 },
            new PlayerProfile { PlayerId = "p3", Username = "Tail", Rating = 50 }
        ]);

        var board = await svc.GetLeaderboardAsync("p3", limit: 2);

        Assert.Equal(2, board.Items.Count);
        Assert.NotNull(board.CurrentPlayer);
        Assert.Equal(3, board.CurrentPlayer!.Position);
        Assert.Equal("Beginner", board.CurrentPlayer.RankName);
    }

    [Fact] // UTCID09 [A]
    public async Task UTCID09_GetPlayerRank_UnknownPlayerId_ReturnsNull()
    {
        var svc = CreateSut();

        var rank = await svc.GetPlayerRankAsync("nonexistent-player");

        Assert.Null(rank);
    }
}
