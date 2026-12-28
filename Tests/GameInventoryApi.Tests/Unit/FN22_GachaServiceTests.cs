using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-22: GachaService.PullAsync (F-12; BR-20, BR-21, BR-22)
/// Tests gem deduction, single/10x pull counts, hard pity at 80 pulls, and banner/balance validation.
/// </summary>
public class FN22_GachaServiceTests
{
    private static GachaBanner CreateStandardBanner(bool active = true, DateTime? start = null, DateTime? expiry = null, int pityThreshold = 80) => new()
    {
        Id = "banner-std",
        Name = "Standard Summon",
        IsActive = active,
        StartDate = start,
        ExpiryDate = expiry,
        PityThreshold = pityThreshold,
        PullOptions =
        [
            new PullOption { PullType = PullType.Single, Price = 160 },
            new PullOption { PullType = PullType.Ten, Price = 1500 }
        ],
        Items =
        [
            new BannerItem { Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, RewardTier = 1, Weight = 90, IsFeatured = false },
            new BannerItem { Reward = new Reward { Type = RewardType.Unit, DefinitionId = 6, ClassId = 6 }, RewardTier = 3, Weight = 10, IsFeatured = true }
        ]
    };

    private static (GachaService Service, PlayerProfile Profile, InMemoryMongoRepository<GachaResult> Results)
        CreateSut(GachaBanner? banner, int playerGems = 2000, int pullsSinceRare = 0, string onboardingStage = "Completed")
    {
        var profile = new PlayerProfile
        {
            Id = "prof-1",
            PlayerId = "p1",
            Gems = playerGems,
            OnboardingStage = onboardingStage,
            GachaPityByBanner = new Dictionary<string, GachaPityState>
            {
                ["banner-std"] = new GachaPityState { PullsSinceRare = pullsSinceRare, GuaranteedFeatured = true }
            }
        };

        var bannerSvc = new Mock<IGachaBannerService>();
        bannerSvc.Setup(b => b.GetByIdAsync("banner-std")).ReturnsAsync(banner);

        var profileSvc = new Mock<IPlayerProfileService>();
        profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>>()))
            .ReturnsAsync(profile);
        profileSvc.Setup(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<PlayerProfile>())).Returns(Task.CompletedTask);

        var actionSvc = new Mock<IActionService>();
        actionSvc.Setup(a => a.LogActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>()))
            .ReturnsAsync(new GameInventoryApi.Models.Action());

        var results = new InMemoryMongoRepository<GachaResult>();
        var svc = new GachaService(bannerSvc.Object, profileSvc.Object, results, actionSvc.Object);
        return (svc, profile, results);
    }

    [Fact] // UTCID01 [N] -> TC-152
    public async Task UTCID01_PullAsync_SinglePullWith160Gems_Deducts160AndReturns1Item()
    {
        var (svc, profile, results) = CreateSut(CreateStandardBanner(), playerGems: 160);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Null(err);
        Assert.NotNull(resp);
        Assert.Single(resp!.Results);
        Assert.Equal(160, resp.GemsSpent);
        Assert.Equal(0, resp.GemsRemaining);
        Assert.Single(await results.GetAllAsync());
        Assert.Equal(0, profile.Gems);
    }

    [Fact] // UTCID02 [N]
    public async Task UTCID02_PullAsync_TenPullWith1500Gems_Deducts1500AndReturns10Items()
    {
        var (svc, _, _) = CreateSut(CreateStandardBanner(), playerGems: 1500);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Ten);

        Assert.Null(err);
        Assert.Equal(10, resp!.Results.Count);
        Assert.Equal(1500, resp.GemsSpent);
        int expectedComp = resp.Results.Sum(r => r.CompensationGems);
        Assert.Equal(expectedComp, resp.GemsRemaining);
    }

    [Fact] // UTCID03 [B] -> TC-153
    public async Task UTCID03_PullAsync_At79PullsHardPity80_GuaranteesFeaturedUnitAndResetsPityToZero()
    {
        var (svc, profile, _) = CreateSut(CreateStandardBanner(pityThreshold: 80), playerGems: 160, pullsSinceRare: 79);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Null(err);
        Assert.Equal(RewardType.Unit, resp!.Results[0].Reward.Type);
        Assert.Equal(6, resp.Results[0].Reward.DefinitionId);
        Assert.Equal(0, profile.GachaPityByBanner["banner-std"].PullsSinceRare);
    }

    [Fact] // UTCID04 [B]
    public async Task UTCID04_PullAsync_159GemsFor160Cost_RejectedWithoutMutation()
    {
        var (svc, profile, results) = CreateSut(CreateStandardBanner(), playerGems: 159);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Null(resp);
        Assert.Contains("Not enough gems", err!);
        Assert.Equal(159, profile.Gems);
        Assert.Empty(await results.GetAllAsync());
    }

    [Fact] // UTCID05 [A] -> TC-154
    public async Task UTCID05_PullAsync_InactiveBanner_ReturnsError()
    {
        var (svc, _, _) = CreateSut(CreateStandardBanner(active: false), playerGems: 2000);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Null(resp);
        Assert.Contains("inactive", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID06 [A]
    public async Task UTCID06_PullAsync_ExpiredBanner_ReturnsExpiredError()
    {
        var (svc, _, _) = CreateSut(CreateStandardBanner(expiry: DateTime.UtcNow.AddMinutes(-1)), playerGems: 2000);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Null(resp);
        Assert.Contains("expired", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID07 [A]
    public async Task UTCID07_PullAsync_UnavailablePullOptionFive_ReturnsError()
    {
        var (svc, _, _) = CreateSut(CreateStandardBanner(), playerGems: 2000);

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Five);

        Assert.Null(resp);
        Assert.Contains("not available", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID08 [B]
    public async Task UTCID08_PullAsync_NeedGachaTutorialStage_SinglePullBlockedMustBe10x()
    {
        var (svc, _, _) = CreateSut(CreateStandardBanner(), playerGems: 1500, onboardingStage: "NeedGacha");

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Null(resp);
        Assert.Contains("10x Summon", err!);
    }

    [Fact] // UTCID09 [N]
    public async Task UTCID09_PullAsync_NeedGachaTutorialStage_TenPullGrantsFixedDruidAndAdvancesOnboarding()
    {
        var (svc, profile, _) = CreateSut(CreateStandardBanner(), playerGems: 1500, onboardingStage: "NeedGacha");

        var (resp, err) = await svc.PullAsync("p1", "banner-std", PullType.Ten);

        Assert.Null(err);
        Assert.Equal(10, resp!.Results.Count);
        Assert.Equal(6, resp.Results[0].Reward.DefinitionId);
        Assert.Equal("NeedUnitConfig", profile.OnboardingStage);
    }

    /// <summary>Every pull is a unit, and by weight always the off-banner one: a featured unit can only come from the guarantee.</summary>
    private static GachaBanner CreateUnluckyBanner() => new()
    {
        Id = "banner-std", Name = "Slay them all!", IsActive = true, PityThreshold = 30,
        PullOptions = [new PullOption { PullType = PullType.Single, Price = 0 }, new PullOption { PullType = PullType.Ten, Price = 0 }],
        Items =
        [
            new BannerItem { Reward = new Reward { Type = RewardType.Unit, DefinitionId = 1, ClassId = 1 }, RewardTier = 3, Weight = 100 },
            new BannerItem { Reward = new Reward { Type = RewardType.Unit, DefinitionId = 7, ClassId = 3 }, RewardTier = 3, Weight = 0, IsFeatured = true }
        ]
    };

    [Fact] // UTCID10 [N]
    public async Task UTCID10_PullAsync_AfterAnOffBannerUnit_TheNextUnitIsFeatured_WithoutWaitingForPity()
    {
        var (svc, profile, _) = CreateSut(CreateUnluckyBanner());
        profile.GachaPityByBanner["banner-std"].GuaranteedFeatured = false;

        var (resp, _) = await svc.PullAsync("p1", "banner-std", PullType.Ten);

        Assert.Equal([1, 7, 1, 7, 1, 7, 1, 7, 1, 7], resp!.Results.Select(r => r.Reward.DefinitionId));
        Assert.False(resp.GuaranteedFeatured);

        (resp, _) = await svc.PullAsync("p1", "banner-std", PullType.Single);
        Assert.Equal(1, resp!.Results[0].Reward.DefinitionId);
        Assert.True(resp.GuaranteedFeatured);
    }

    [Theory] // UTCID11 [B]
    [InlineData(28, false)]
    [InlineData(29, true)]
    [InlineData(65, true)] // counters from before the threshold was lowered
    public async Task UTCID11_PullAsync_Pity30_ForcesAUnitWithTheBannersOwnOdds(int pullsBefore, bool forced)
    {
        var banner = CreateUnluckyBanner();
        banner.Items.Add(new BannerItem { Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, RewardTier = 1, Weight = 1_000_000_000 });
        var (svc, profile, _) = CreateSut(banner, pullsSinceRare: pullsBefore);
        profile.GachaPityByBanner["banner-std"].GuaranteedFeatured = false;

        var (resp, _) = await svc.PullAsync("p1", "banner-std", PullType.Single);

        Assert.Equal(forced ? RewardType.Unit : RewardType.Weapon, resp!.Results[0].Reward.Type);
        Assert.Equal(forced ? 0 : pullsBefore + 1, resp.PullsSinceRare);
        if (forced) Assert.Equal(1, resp.Results[0].Reward.DefinitionId); // 100 to 0 against the featured one, not 50/50
    }
}
