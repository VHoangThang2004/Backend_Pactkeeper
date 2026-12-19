using System.Net;
using System.Net.Http.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.Integration;

/// <summary>
/// API Integration tests for Game Economy: Gacha (F-12), Shop (F-13), and PayOS Payment (F-14).
/// Verifies rejected inputs (400) and missing permissions (401/403) at the real HTTP boundary.
/// </summary>
public class EconomyAndPaymentApiTests
{
    private static GachaBanner SeedActiveBanner(BackendTestServerFactory host)
    {
        var banner = new GachaBanner
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Standard Summon",
            IsActive = true,
            PityThreshold = 80,
            PullOptions =
            [
                new PullOption { PullType = PullType.Single, Price = 160 },
                new PullOption { PullType = PullType.Ten, Price = 1500 }
            ],
            Items =
            [
                new BannerItem { Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, RewardTier = 1, Weight = 90 },
                new BannerItem { Reward = new Reward { Type = RewardType.Unit, DefinitionId = 3, ClassId = 3 }, RewardTier = 3, Weight = 10, IsFeatured = true }
            ]
        };
        host.Banners.CreateAsync(banner).Wait();
        return banner;
    }

    [Fact] // TC-155 [Integration | F-12 | exception or permission]
    public async Task TC155_GachaPull_InsufficientGems159For160Cost_Returns400AndPreservesBalance()
    {
        using var host = new BackendTestServerFactory();
        var banner = SeedActiveBanner(host);
        var (user, _) = host.SeedPlayer("poor_puller", gems: 159);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var profile = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(159, profile!.Gems);
    }

    [Fact] // TC-156 [Integration | F-12 | exception or permission]
    public async Task TC156_GachaPull_AnonymousGets401AndModeratorGets403()
    {
        using var host = new BackendTestServerFactory();
        var banner = SeedActiveBanner(host);
        var mod = host.SeedStaff("mod_gacha", "Moderator");

        var anonRes = await host.Client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single));
        using var modClient = host.CreateAuthenticatedClient(mod.Id, mod.Username, mod.Role);
        var modRes = await modClient.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single));

        Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, modRes.StatusCode);
    }

    [Fact] // TC-163 [Integration | F-13 | exception or permission]
    public async Task TC163_ShopPurchase_ExceedingDailyLimit_Returns400BadRequest()
    {
        using var host = new BackendTestServerFactory();
        var shop = new Shop
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Daily Shop",
            IsActive = true,
            ResetPeriod = PurchaseLimitReset.Daily,
            Items =
            [
                new ShopItem
                {
                    Id = "item-sword",
                    Price = 100,
                    PurchaseLimit = 2,
                    Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7, Amount = 1 }
                }
            ]
        };
        await host.Shops.CreateAsync(shop);
        var (user, _) = host.SeedPlayer("shop_buyer", gems: 1000);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsJsonAsync("/api/shop/purchase", new ShopPurchaseRequestDto(shop.Id, "item-sword", 3));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("Purchase limit reached", body);
    }

    [Fact] // TC-164 [Integration | F-13 | exception or permission]
    public async Task TC164_ShopAdminCreate_PlayerRoleBlockedWith403Forbidden()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("player_not_admin");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsJsonAsync("/api/shop", new
        {
            Name = "Unauthorized Shop",
            Description = "Should fail",
            ResetPeriod = "Daily",
            Items = Array.Empty<object>()
        });

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact] // TC-171 [Integration | F-14 | exception or permission]
    public async Task TC171_PaymentCreateOrder_UnavailableOrUnknownPack_Returns400BadRequest()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("payer_bad_pack");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsJsonAsync("/api/Payment/create-order", new { packId = ObjectId.GenerateNewId().ToString() });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact] // TC-172 [Integration | F-14 | exception or permission]
    public async Task TC172_PaymentSecurity_OtherPlayerCannotCancelOrderAndPlayerCannotViewAdminOrders()
    {
        using var host = new BackendTestServerFactory();
        var (owner, _) = host.SeedPlayer("order_owner");
        var (other, _) = host.SeedPlayer("order_intruder");
        await host.PurchaseOrders.CreateAsync(new PurchaseOrder
        {
            OrderCode = 777001,
            PlayerId = owner.Id,
            GemsAmount = 300,
            Amount = 49000,
            Status = PurchaseOrderStatus.Pending
        });

        using var intruderClient = host.CreateAuthenticatedClient(other.Id, other.Username, "Player");
        var cancelRes = await intruderClient.PostAsync("/api/Payment/cancel-order/777001", null);
        var adminOrdersRes = await intruderClient.GetAsync("/api/Payment/admin/orders");

        Assert.Equal(HttpStatusCode.Forbidden, cancelRes.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, adminOrdersRes.StatusCode);
    }
}
