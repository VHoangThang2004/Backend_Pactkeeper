using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

public class RankingServiceTests
{
    private readonly RankingService _sut;

    public RankingServiceTests()
    {
        var repoMock = new Mock<IMongoRepository<PlayerProfile>>();
        _sut = new RankingService(repoMock.Object);
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public void UTCID01_CalculateRatingDelta_EqualRating_ReturnsStandardDelta()
    {
        var (gain, loss) = _sut.CalculateRatingDelta(0, 0);
        Assert.Equal(16, gain);
        Assert.Equal(13, loss);
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "N")]
    public void UTCID02_CalculateRatingDelta_UnderdogWins_ReturnsHigherDelta()
    {
        var (gain, loss) = _sut.CalculateRatingDelta(0, 400);
        Assert.Equal(29, gain);
        Assert.Equal(23, loss);
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public void UTCID03_CalculateRatingDelta_FavoriteWins_ClampsToMinimumDelta()
    {
        var (gain, loss) = _sut.CalculateRatingDelta(400, 0);
        Assert.Equal(15, gain);
        Assert.Equal(12, loss);
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "B")]
    public void UTCID04_CalculateRatingDelta_ExtremeUnderdog_StaysWithinUpperClamp()
    {
        var (gain, loss) = _sut.CalculateRatingDelta(0, 1200);
        Assert.Equal(32, gain);
        Assert.Equal(26, loss);
        Assert.InRange(gain, 15, 35);
        Assert.InRange(loss, 12, 28);
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "B")]
    public void UTCID05_CalculateRankTier_LowerBoundaries_ReturnsBeginnerAndMaster()
    {
        Assert.Equal(0, _sut.CalculateRankTier(0));
        Assert.Equal("Beginner", _sut.GetRankName(0));
        Assert.Equal(0, _sut.CalculateRankTier(99));
        Assert.Equal(1, _sut.CalculateRankTier(100));
        Assert.Equal("Master", _sut.GetRankName(1));
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "N")]
    public void UTCID06_CalculateRankTier_MidTiers_ReturnsCaptainPactkeeperWarlord()
    {
        Assert.Equal(2, _sut.CalculateRankTier(200));
        Assert.Equal("Captain", _sut.GetRankName(2));
        Assert.Equal(3, _sut.CalculateRankTier(300));
        Assert.Equal("Pactkeeper", _sut.GetRankName(3));
        Assert.Equal(4, _sut.CalculateRankTier(400));
        Assert.Equal("Warlord", _sut.GetRankName(4));
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "B")]
    public void UTCID07_CalculateRankTier_UpperBoundaries_ReturnsGrandCommanderAndUnion()
    {
        Assert.Equal(5, _sut.CalculateRankTier(500));
        Assert.Equal("Grand Commander", _sut.GetRankName(5));
        Assert.Equal(5, _sut.CalculateRankTier(599));
        Assert.Equal(6, _sut.CalculateRankTier(600));
        Assert.Equal("Union", _sut.GetRankName(6));
        Assert.Equal(6, _sut.CalculateRankTier(999));
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID08")]
    [Trait("Type", "A")]
    public void UTCID08_CalculateRankTier_NegativeRating_FallsBackToTierZero()
    {
        int tier = _sut.CalculateRankTier(-50);
        Assert.Equal(0, tier);
        Assert.Equal("Beginner", _sut.GetRankName(tier));
    }

    [Fact]
    [Trait("Function", "FN01")]
    [Trait("UTCID", "UTCID09")]
    [Trait("Type", "A")]
    public void UTCID09_GetRankName_OutOfRangeTier_ReturnsBeginnerFallback()
    {
        Assert.Equal("Beginner", _sut.GetRankName(-1));
        Assert.Equal("Beginner", _sut.GetRankName(99));
    }
}
