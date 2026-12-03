using System.Linq.Expressions;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

public class ShopServiceTests
{
    private readonly Mock<IMongoRepository<Shop>> _shopRepo = new();
    private readonly Mock<IMongoRepository<ShopPurchaseRecord>> _recordRepo = new();
    private readonly Mock<IPlayerProfileService> _profileSvc = new();
    private readonly Mock<IActionService> _actionSvc = new();
    private readonly ShopService _sut;

    public ShopServiceTests()
    {
        _sut = new ShopService(_shopRepo.Object, _recordRepo.Object, _profileSvc.Object, _actionSvc.Object);
    }

    private static Shop CreateShop(PurchaseLimitReset reset = PurchaseLimitReset.Daily, int? limit = 2, int price = 100) => new()
    {
        Id = "shop-1",
        Name = "Daily Shop",
        IsActive = true,
        ResetPeriod = reset,
        Items =
        [
            new ShopItem
            {
                Id = "item-1",
                Price = price,
                PurchaseLimit = limit,
                RewardTier = 1,
                Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 200, Amount = 1 }
            }
        ]
    };

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public void UTCID01_IsShopOpenNow_WithinDailyWindow_ReturnsTrue()
    {
        var shop = CreateShop();
        shop.DailyStartTime = new TimeSpan(8, 0, 0);
        shop.DailyEndTime = new TimeSpan(20, 0, 0);

        Assert.True(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "B")]
    public void UTCID02_IsShopOpenNow_ExactStartAndEndBoundaries_InclusiveStartExclusiveEnd()
    {
        var shop = CreateShop();
        shop.DailyStartTime = new TimeSpan(8, 0, 0);
        shop.DailyEndTime = new TimeSpan(20, 0, 0);

        Assert.True(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc)));
        Assert.False(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public void UTCID03_IsShopOpenNow_OvernightWindow_HandlesMidnightWrap()
    {
        var shop = CreateShop();
        shop.DailyStartTime = new TimeSpan(22, 0, 0);
        shop.DailyEndTime = new TimeSpan(4, 0, 0);

        Assert.True(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 3, 23, 30, 0, DateTimeKind.Utc)));
        Assert.True(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 4, 2, 0, 0, DateTimeKind.Utc)));
        Assert.False(ShopService.IsShopOpenNow(shop, new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "A")]
    public void UTCID04_IsShopOpenNow_InactiveOrExpiredShop_ReturnsFalse()
    {
        var inactive = CreateShop();
        inactive.IsActive = false;
        Assert.False(ShopService.IsShopOpenNow(inactive, DateTime.UtcNow));

        var expired = CreateShop();
        expired.ExpiryDate = DateTime.UtcNow.AddSeconds(-10);
        Assert.False(ShopService.IsShopOpenNow(expired, DateTime.UtcNow));
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "N")]
    public async Task UTCID05_PurchaseItemAsync_ValidPurchase_DeductsGemsAndCreatesRecord()
    {
        var shop = CreateShop(limit: 3, price: 100);
        var profile = new PlayerProfile { Id = "p1", PlayerId = "player-1", Gems = 500 };

        _shopRepo.Setup(r => r.GetByIdAsync("shop-1")).ReturnsAsync(shop);
        _recordRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<ShopPurchaseRecord, bool>>>())).ReturnsAsync((ShopPurchaseRecord?)null);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PurchaseItemAsync("player-1", "shop-1", "item-1", quantity: 1);

        Assert.Null(err);
        Assert.NotNull(res);
        Assert.True(res!.Success);
        Assert.Equal(400, res.GemsRemaining);
        Assert.Equal(2, res.RemainingPurchases);
        _recordRepo.Verify(r => r.CreateAsync(It.IsAny<ShopPurchaseRecord>()), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "B")]
    public async Task UTCID06_PurchaseItemAsync_DailyResetNextDay_ResetsPurchasedQuota()
    {
        var shop = CreateShop(reset: PurchaseLimitReset.Daily, limit: 1, price: 100);
        var profile = new PlayerProfile { Id = "p1", PlayerId = "player-1", Gems = 300 };
        var yesterdayRecord = new ShopPurchaseRecord
        {
            Id = "rec-1",
            PlayerId = "player-1",
            ShopId = "shop-1",
            ShopItemId = "item-1",
            Quantity = 1,
            LastPurchasedAt = DateTime.UtcNow.AddDays(-1)
        };

        _shopRepo.Setup(r => r.GetByIdAsync("shop-1")).ReturnsAsync(shop);
        _recordRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<ShopPurchaseRecord, bool>>>())).ReturnsAsync(yesterdayRecord);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PurchaseItemAsync("player-1", "shop-1", "item-1", quantity: 1);

        Assert.Null(err);
        Assert.True(res!.Success);
        Assert.Equal(0, res.RemainingPurchases);
        Assert.Equal(1, yesterdayRecord.Quantity);
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "A")]
    public async Task UTCID07_PurchaseItemAsync_ExceedsPurchaseLimit_ReturnsError()
    {
        var shop = CreateShop(reset: PurchaseLimitReset.Lifetime, limit: 1, price: 100);
        var existingRecord = new ShopPurchaseRecord
        {
            Id = "rec-1",
            PlayerId = "player-1",
            ShopId = "shop-1",
            ShopItemId = "item-1",
            Quantity = 1,
            LastPurchasedAt = DateTime.UtcNow
        };

        _shopRepo.Setup(r => r.GetByIdAsync("shop-1")).ReturnsAsync(shop);
        _recordRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<ShopPurchaseRecord, bool>>>())).ReturnsAsync(existingRecord);

        var (res, err) = await _sut.PurchaseItemAsync("player-1", "shop-1", "item-1", quantity: 1);

        Assert.Null(res);
        Assert.Contains("Purchase limit reached", err);
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID08")]
    [Trait("Type", "A")]
    public async Task UTCID08_PurchaseItemAsync_InsufficientGems_ReturnsError()
    {
        var shop = CreateShop(limit: 5, price: 500);
        var profile = new PlayerProfile { Id = "p1", PlayerId = "player-1", Gems = 100 };

        _shopRepo.Setup(r => r.GetByIdAsync("shop-1")).ReturnsAsync(shop);
        _recordRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<ShopPurchaseRecord, bool>>>())).ReturnsAsync((ShopPurchaseRecord?)null);
        _profileSvc.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (res, err) = await _sut.PurchaseItemAsync("player-1", "shop-1", "item-1", quantity: 1);

        Assert.Null(res);
        Assert.Contains("Not enough gems", err);
    }

    [Fact]
    [Trait("Function", "FN03")]
    [Trait("UTCID", "UTCID09")]
    [Trait("Type", "A")]
    public async Task UTCID09_PurchaseItemAsync_ZeroQuantity_ReturnsValidationError()
    {
        var (res, err) = await _sut.PurchaseItemAsync("player-1", "shop-1", "item-1", quantity: 0);

        Assert.Null(res);
        Assert.Equal("Quantity must be at least 1.", err);
    }
}
