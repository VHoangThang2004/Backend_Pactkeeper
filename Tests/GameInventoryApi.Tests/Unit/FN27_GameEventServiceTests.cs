using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-27: GameEventService (F-16, F-14; BR-30)
/// Tests Vietnam UTC+7 date boundary, 7-day login claim, Ascension level milestone, and X2 First Top-Up bonus.
/// </summary>
public class FN27_GameEventServiceTests
{
    private static (GameEventService Service, PlayerProfile Profile, InMemoryMongoRepository<PlayerEventProgress> ProgressRepo)
        CreateSut(int level = 1, int gems = 0)
    {
        var configs = new InMemoryMongoRepository<GameEventConfig>();
        var progresses = new InMemoryMongoRepository<PlayerEventProgress>();
        var packs = new InMemoryMongoRepository<TopUpPack>([
            new TopUpPack { Id = "pack-1", Name = "Pack 1", GemsAmount = 300, PriceVnd = 49000, IsAvailable = true }
        ]);
        var orders = new InMemoryMongoRepository<PurchaseOrder>();
        var profile = new PlayerProfile { Id = "prof-1", PlayerId = "p1", Level = level, Gems = gems };

        var profileSvc = new Mock<IPlayerProfileService>();
        profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>>()))
            .ReturnsAsync(profile);
        profileSvc.Setup(p => p.AddGemsAsync("p1", It.IsAny<int>()))
            .Callback<string, int>((_, amount) => profile.Gems += amount)
            .Returns(Task.CompletedTask);

        return (new GameEventService(configs, progresses, profileSvc.Object, packs, orders), profile, progresses);
    }

    [Fact] // UTCID01 [B]
    public void UTCID01_GetVietnamDateKey_Utc1659vs1700_CrossesMidnightUtcPlus7()
    {
        var beforeMidnightVn = new DateTime(2026, 12, 19, 16, 59, 59, DateTimeKind.Utc);
        var atMidnightVn = new DateTime(2026, 12, 19, 17, 0, 0, DateTimeKind.Utc);

        Assert.Equal("2026-12-19", GameEventService.GetVietnamDateKey(beforeMidnightVn));
        Assert.Equal("2026-12-20", GameEventService.GetVietnamDateKey(atMidnightVn));
    }

    [Fact] // UTCID02 [N]
    public async Task UTCID02_ClaimLoginDay_Day1Unlocked_CreditsGemsAndMarksClaimed()
    {
        var (svc, profile, _) = CreateSut(level: 1, gems: 0);

        var res = await svc.ClaimLoginDayAsync("p1", day: 1);

        Assert.True(res.Success);
        Assert.True(res.RewardGemsGranted > 0);
        Assert.Equal(res.RewardGemsGranted, profile.Gems);
    }

    [Fact] // UTCID03 [B]
    public async Task UTCID03_ClaimLoginDay_DuplicateClaimDay1_RejectedWithoutDoubleCredit()
    {
        var (svc, profile, _) = CreateSut(level: 1, gems: 0);
        var first = await svc.ClaimLoginDayAsync("p1", day: 1);
        var gemsAfterFirst = profile.Gems;

        var second = await svc.ClaimLoginDayAsync("p1", day: 1);

        Assert.True(first.Success);
        Assert.False(second.Success);
        Assert.Contains("already been claimed", second.Message);
        Assert.Equal(gemsAfterFirst, profile.Gems);
    }

    [Fact] // UTCID04 [A]
    public async Task UTCID04_ClaimLoginDay_OutOfRangeDay0Or8_RejectedAsInvalid()
    {
        var (svc, _, _) = CreateSut();

        var r0 = await svc.ClaimLoginDayAsync("p1", day: 0);
        var r8 = await svc.ClaimLoginDayAsync("p1", day: 8);

        Assert.False(r0.Success);
        Assert.False(r8.Success);
        Assert.Equal("Invalid login day.", r0.Message);
    }

    [Fact] // UTCID05 [B]
    public async Task UTCID05_ClaimLoginDay_LockedFutureDay2OnFirstDay_Rejected()
    {
        var (svc, _, _) = CreateSut();

        var res = await svc.ClaimLoginDayAsync("p1", day: 2);

        Assert.False(res.Success);
        Assert.Contains("not unlocked yet", res.Message);
    }

    [Fact] // UTCID06 [B]
    public async Task UTCID06_ClaimAscension_BelowRequiredLevel_RejectedWithCurrentLevelMessage()
    {
        var (svc, _, _) = CreateSut(level: 4);

        var res = await svc.ClaimAscensionRewardAsync("p1", requiredLevel: 5);

        Assert.False(res.Success);
        Assert.Contains("Reach Level 5", res.Message);
    }

    [Fact] // UTCID07 [N]
    public async Task UTCID07_ClaimAscension_AtExactLevel5_CreditsMilestoneGems()
    {
        var (svc, profile, _) = CreateSut(level: 5, gems: 100);

        var res = await svc.ClaimAscensionRewardAsync("p1", requiredLevel: 5);

        Assert.True(res.Success);
        Assert.True(res.RewardGemsGranted > 0);
        Assert.Equal(100 + res.RewardGemsGranted, profile.Gems);
    }

    [Fact] // UTCID08 [B]
    public async Task UTCID08_TryConsumeX2FirstTopUpBonus_GrantsOncePerPackThenZeroOnRepeat()
    {
        var (svc, _, _) = CreateSut();

        int firstBonus = await svc.TryConsumeX2FirstTopUpBonusAsync("p1", "pack-1", 300);
        int secondBonus = await svc.TryConsumeX2FirstTopUpBonusAsync("p1", "pack-1", 300);

        Assert.Equal(300, firstBonus);
        Assert.Equal(0, secondBonus);
    }
}
