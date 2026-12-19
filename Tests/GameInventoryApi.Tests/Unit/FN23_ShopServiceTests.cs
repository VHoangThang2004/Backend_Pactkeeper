using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-23: ShopService (F-13; BR-23)
/// Tests shop open-window logic, gem deduction, and Lifetime / Daily / Weekly purchase limit resets.
/// </summary>
public class FN23_ShopServiceTests
{
    private static Shop CreateShop(PurchaseLimitReset resetPeriod = PurchaseLimitReset.Daily, int? limit = 2, int price = 100, bool active = true) => new()
    {
        Id = "shop-1",
        Name = "Daily Armory",
        IsActive = active,
        ResetPeriod = resetPeriod,
        Items =
        [
            new ShopItem
            {
                Id = "item-1",
                Price = price,
                PurchaseLimit = limit,
                RewardTier = 1,
                Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7, Amount = 1 }
            }
        ]
    };

    private static (ShopService Service, PlayerProfile Profile, InMemoryMongoRepository<ShopPurchaseRecord> Records)
        CreateSut(Shop shop, int gems = 500, ShopPurchaseRecord? existingRecord = null)
    {
        var shops = new InMemoryMongoRepository<Shop>([shop]);
        var records = new InMemoryMongoRepository<ShopPurchaseRecord>(existingRecord != null ? [existingRecord] : null);
        var profile = new PlayerProfile { Id = "prof-1", PlayerId = "p1", Gems = gems };

        var profileSvc = new Mock<IPlayerProfileService>();
        profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>>()))
            .ReturnsAsync(profile);
        profileSvc.Setup(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<PlayerProfile>())).Returns(Task.CompletedTask);

        var actionSvc = new Mock<IActionService>();
        actionSvc.Setup(a => a.LogActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>()))
            .ReturnsAsync(new GameInventoryApi.Models.Action());

        return (new ShopService(shops, records, profileSvc.Object, actionSvc.Object), profile, records);
    }

    [Fact] // UTCID01 [N] -> TC-160
    public async Task UTCID01_PurchaseItem_ValidQuantityWithinLimit_DeductsGemsAndTracksRemaining()
    {
        var (svc, profile, _) = CreateSut(CreateShop(PurchaseLimitReset.Daily, limit: 2, price: 100), gems: 500);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 1);

        Assert.Null(err);
        Assert.NotNull(resp);
        Assert.Equal(100, resp!.GemsSpent);
        Assert.Equal(400, resp.GemsRemaining);
        Assert.Equal(1, resp.RemainingPurchases);
        Assert.Equal(400, profile.Gems);
    }

    [Fact] // UTCID02 [B] -> TC-161
    public async Task UTCID02_PurchaseItem_ExactLimitQuantity2Of2_SucceedsWithZeroRemaining()
    {
        var (svc, _, _) = CreateSut(CreateShop(PurchaseLimitReset.Daily, limit: 2, price: 100), gems: 200);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 2);

        Assert.Null(err);
        Assert.Equal(0, resp!.RemainingPurchases);
        Assert.Equal(0, resp.GemsRemaining);
    }

    [Fact] // UTCID03 [B]
    public async Task UTCID03_PurchaseItem_ExceedingDailyLimitSameDay_Rejected()
    {
        var record = new ShopPurchaseRecord
        {
            PlayerId = "p1",
            ShopId = "shop-1",
            ShopItemId = "item-1",
            Quantity = 2,
            LastPurchasedAt = DateTime.UtcNow
        };
        var (svc, _, _) = CreateSut(CreateShop(PurchaseLimitReset.Daily, limit: 2, price: 100), gems: 500, existingRecord: record);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 1);

        Assert.Null(resp);
        Assert.Contains("Purchase limit reached", err!);
    }

    [Fact] // UTCID04 [N]
    public async Task UTCID04_PurchaseItem_DailyResetAfterUtcMidnight_AllowsFreshPurchase()
    {
        var yesterday = DateTime.UtcNow.Date.AddHours(-2);
        var record = new ShopPurchaseRecord
        {
            PlayerId = "p1",
            ShopId = "shop-1",
            ShopItemId = "item-1",
            Quantity = 2,
            LastPurchasedAt = yesterday
        };
        var (svc, _, _) = CreateSut(CreateShop(PurchaseLimitReset.Daily, limit: 2, price: 100), gems: 500, existingRecord: record);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 1);

        Assert.Null(err);
        Assert.Equal(1, resp!.RemainingPurchases);
    }

    [Fact] // UTCID05 [B]
    public async Task UTCID05_PurchaseItem_LifetimeLimitNeverResetsEvenAfter30Days()
    {
        var oldRecord = new ShopPurchaseRecord
        {
            PlayerId = "p1",
            ShopId = "shop-1",
            ShopItemId = "item-1",
            Quantity = 1,
            LastPurchasedAt = DateTime.UtcNow.AddDays(-30)
        };
        var (svc, _, _) = CreateSut(CreateShop(PurchaseLimitReset.Lifetime, limit: 1, price: 100), gems: 500, existingRecord: oldRecord);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 1);

        Assert.Null(resp);
        Assert.Contains("Purchase limit reached", err!);
    }

    [Fact] // UTCID06 [A] -> TC-162
    public async Task UTCID06_PurchaseItem_QuantityZeroOrNegative_Rejected()
    {
        var (svc, _, _) = CreateSut(CreateShop(), gems: 500);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 0);

        Assert.Null(resp);
        Assert.Equal("Quantity must be at least 1.", err);
    }

    [Fact] // UTCID07 [A]
    public async Task UTCID07_PurchaseItem_InsufficientGems_RejectedWithoutSavingRecord()
    {
        var (svc, _, records) = CreateSut(CreateShop(price: 100), gems: 99);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 1);

        Assert.Null(resp);
        Assert.Contains("Not enough gems", err!);
        Assert.Empty(await records.GetAllAsync());
    }

    [Fact] // UTCID08 [A]
    public async Task UTCID08_PurchaseItem_InactiveShop_ReturnsError()
    {
        var (svc, _, _) = CreateSut(CreateShop(active: false), gems: 500);

        var (resp, err) = await svc.PurchaseItemAsync("p1", "shop-1", "item-1", quantity: 1);

        Assert.Null(resp);
        Assert.Contains("inactive", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID09 [B]
    public void UTCID09_IsShopOpenNow_DailyTimeWindowBoundary_StartInclusiveEndExclusive()
    {
        var shop = CreateShop();
        shop.DailyStartTime = new TimeSpan(8, 0, 0);
        shop.DailyEndTime = new TimeSpan(18, 0, 0);

        Assert.True(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 19, 8, 0, 0, DateTimeKind.Utc)));
        Assert.False(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 19, 18, 0, 0, DateTimeKind.Utc)));
    }
}
