using System.Linq.Expressions;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

public class GachaServiceTests
{
    private readonly Mock<IGachaBannerService> _bannerSvc = new();
    private readonly Mock<IPlayerProfileService> _profileSvc = new();
    private readonly Mock<IMongoRepository<GachaResult>> _resultRepo = new();
    private readonly Mock<IActionService> _actionSvc = new();
    private readonly GachaService _sut;

    public GachaServiceTests()
    {
        _sut = new GachaService(_bannerSvc.Object, _profileSvc.Object, _resultRepo.Object, _actionSvc.Object);
    }

    private static GachaBanner CreateActiveBanner(int? pityThreshold = 80) => new()
    {
        Id = "banner-1",
        Name = "Standard Banner",
        IsActive = true,
        PityThreshold = pityThreshold,
        PullOptions =
        [
            new PullOption { PullType = PullType.Single, Price = 160 },
            new PullOption { PullType = PullType.Ten, Price = 1500 },
        ],
        Items =
        [
            new BannerItem
            {
                Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 101, Amount = 1 },
                Weight = 95,
                IsFeatured = false,
                RewardTier = 1
            },
            new BannerItem
            {
                Reward = new Reward { Type = RewardType.Unit, DefinitionId = 50, ClassId = 1, Amount = 1 },
                Weight = 3,
                IsFeatured = true,
                RewardTier = 3
            },
            new BannerItem
            {
                Reward = new Reward { Type = RewardType.Unit, DefinitionId = 51, ClassId = 2, Amount = 1 },
                Weight = 2,
                IsFeatured = false,
                RewardTier = 3
            }
        ]
    };

    private static PlayerProfile CreateProfile(int gems = 2000, string stage = "Completed") => new()
    {
        Id = "prof-1",
        PlayerId = "player-1",
        Gems = gems,
        OnboardingStage = stage,
        GachaPityByBanner = new Dictionary<string, GachaPityState>()
    };

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public async Task UTCID01_PullAsync_NormalSinglePull_DeductsGemsAndGrantsOneItem()
    {
        var banner = CreateActiveBanner();
        var profile = CreateProfile(gems: 500);
        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(err);
        Assert.NotNull(res);
        Assert.Single(res!.Results);
        Assert.Equal(160, res.GemsSpent);
        _profileSvc.Verify(p => p.UpdateAsync(profile.Id, profile), Times.Once);
        _resultRepo.Verify(r => r.CreateAsync(It.IsAny<GachaResult>()), Times.Once);
        _actionSvc.Verify(a => a.LogActionAsync("player-1", "GachaPull", It.IsAny<string>(), It.IsAny<Dictionary<string, object>>()), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "N")]
    public async Task UTCID02_PullAsync_NormalTenPull_ReturnsTenResults()
    {
        var banner = CreateActiveBanner();
        var profile = CreateProfile(gems: 2000);
        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Ten);

        Assert.Null(err);
        Assert.NotNull(res);
        Assert.Equal(10, res!.Results.Count);
        Assert.Equal(1500, res.GemsSpent);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public async Task UTCID03_PullAsync_HardPityAtThreshold80_ForcesHighTierAndResetsCounter()
    {
        var banner = CreateActiveBanner(pityThreshold: 80);
        // Set non-featured low tier weight very high so only pity guarantees Tier 3
        banner.Items[0].Weight = 10000;
        var profile = CreateProfile(gems: 500);
        profile.GachaPityByBanner["banner-1"] = new GachaPityState { PullsSinceRare = 79, GuaranteedFeatured = false };

        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(err);
        Assert.NotNull(res);
        Assert.Equal(RewardType.Unit, res!.Results[0].Reward.Type);
        Assert.Equal(0, profile.GachaPityByBanner["banner-1"].PullsSinceRare);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "B")]
    public async Task UTCID04_PullAsync_GuaranteedFeaturedAtPity_GrantsFeaturedAndClearsFlag()
    {
        var banner = CreateActiveBanner(pityThreshold: 80);
        var profile = CreateProfile(gems: 500);
        profile.GachaPityByBanner["banner-1"] = new GachaPityState { PullsSinceRare = 79, GuaranteedFeatured = true };

        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(err);
        Assert.Equal(50, res!.Results[0].Reward.DefinitionId);
        Assert.False(profile.GachaPityByBanner["banner-1"].GuaranteedFeatured);
        Assert.Equal(0, profile.GachaPityByBanner["banner-1"].PullsSinceRare);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "N")]
    public async Task UTCID05_PullAsync_TutorialFixedTenPull_GrantsDeterministicPackAndAdvancesStage()
    {
        var banner = CreateActiveBanner();
        var profile = CreateProfile(gems: 1500, stage: "NeedGacha");

        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Ten);

        Assert.Null(err);
        Assert.Equal(10, res!.Results.Count);
        Assert.Equal(RewardType.Unit, res.Results[0].Reward.Type);
        Assert.Equal(6, res.Results[0].Reward.DefinitionId); // Druid
        Assert.Equal("NeedUnitConfig", profile.OnboardingStage);
        Assert.True(profile.TutorialGachaGemsGranted);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "A")]
    public async Task UTCID06_PullAsync_TutorialStageSinglePull_ReturnsError()
    {
        var banner = CreateActiveBanner();
        var profile = CreateProfile(gems: 1500, stage: "NeedGacha");

        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(res);
        Assert.Contains("10x Summon", err);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "A")]
    public async Task UTCID07_PullAsync_InactiveBanner_ReturnsError()
    {
        var banner = CreateActiveBanner();
        banner.IsActive = false;
        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(res);
        Assert.Equal("Banner not found or inactive.", err);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID08")]
    [Trait("Type", "A")]
    public async Task UTCID08_PullAsync_ExpiredBanner_ReturnsError()
    {
        var banner = CreateActiveBanner();
        banner.ExpiryDate = DateTime.UtcNow.AddMinutes(-1);
        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(res);
        Assert.Equal("Banner has expired.", err);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID09")]
    [Trait("Type", "A")]
    public async Task UTCID09_PullAsync_InsufficientGems_ReturnsErrorWithoutUpdatingProfile()
    {
        var banner = CreateActiveBanner();
        var profile = CreateProfile(gems: 100);
        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(banner);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PullAsync("player-1", "banner-1", PullType.Single);

        Assert.Null(res);
        Assert.Contains("Not enough gems", err);
        _profileSvc.Verify(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<PlayerProfile>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN02")]
    [Trait("UTCID", "UTCID10")]
    [Trait("Type", "B")]
    public async Task UTCID10_GetHistoryAsync_ClampsPaginationAndOrdersDescending()
    {
        var older = new GachaResult { Id = "r1", PlayerId = "player-1", BannerId = "banner-1", BannerName = "Standard", Timestamp = DateTime.UtcNow.AddHours(-2) };
        var newer = new GachaResult { Id = "r2", PlayerId = "player-1", BannerId = "banner-1", BannerName = "", Timestamp = DateTime.UtcNow.AddHours(-1) };

        _resultRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<GachaResult, bool>>>()))
            .ReturnsAsync([older, newer]);
        _bannerSvc.Setup(b => b.GetByIdAsync("banner-1")).ReturnsAsync(new GachaBanner { Id = "banner-1", Name = "Resolved Standard" });

        var history = await _sut.GetHistoryAsync("player-1", "banner-1", page: 0, pageSize: 500);

        Assert.Equal(1, history.Page);
        Assert.Equal(100, history.PageSize);
        Assert.Equal(2, history.TotalCount);
        Assert.Equal("r2", history.Items[0].Id);
        Assert.Equal("Resolved Standard", history.Items[0].BannerName);
    }
}
