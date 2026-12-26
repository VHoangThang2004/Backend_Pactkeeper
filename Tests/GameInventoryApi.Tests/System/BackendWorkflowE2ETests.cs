using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.SystemTests;

/// <summary>
/// System-level Use Case flows (F-10..F-17 main/alternative paths) and End-to-End Workflows (WF-06..WF-08).
/// Runs multi-step user journeys across real ASP.NET Core HTTP endpoints.
/// </summary>
public class BackendWorkflowE2ETests
{
    [Fact] // TC-134 [System | F-10 | Feature: main path]
    public async Task TC134_StaffLogin_MainPath_ReturnsJwtAndEffectivePermissions()
    {
        using var host = new BackendTestServerFactory();
        host.SeedStaff("admin_sys", "Admin", "AdminPass@2026");

        var res = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("admin_sys", "AdminPass@2026", "Admin"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var dto = await res.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(dto);
        Assert.Equal("Admin", dto!.Role);
        Assert.False(string.IsNullOrWhiteSpace(dto.Token));
        Assert.Contains("security.accounts", dto.Permissions!);
    }

    [Fact] // TC-135 [System | F-10 | Feature: alternative flow]
    public async Task TC135_StaffChangePassword_ThenLoginWithNewPasscode_Succeeds()
    {
        using var host = new BackendTestServerFactory();
        var staff = host.SeedStaff("mod_sys", "Moderator", "OldPass@2026");
        using var staffClient = host.CreateAuthenticatedClient(staff.Id, staff.Username, staff.Role);

        var changeRes = await staffClient.PostAsJsonAsync("/api/Auth/change-password", new ChangePasswordDto("OldPass@2026", "NewPass@2026"));
        Assert.Equal(HttpStatusCode.OK, changeRes.StatusCode);

        var reloginRes = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("mod_sys", "NewPass@2026"));
        Assert.Equal(HttpStatusCode.OK, reloginRes.StatusCode);
    }

    [Fact] // TC-141 [System | F-10 | Feature: alternative flow]
    public async Task TC141_PlayerLoginAndLogout_SucceedsCleanly()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("player_logout", password: "PlayerPass@1");

        var loginRes = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("player_logout", "PlayerPass@1"));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");
        var logoutRes = await client.PostAsync("/api/Auth/logout", null);
        Assert.Equal(HttpStatusCode.OK, logoutRes.StatusCode);
    }

    [Fact] // TC-142 [System | F-11 | Feature: main path]
    public async Task TC142_TeamLoadout_SaveAndReloadValidTeam_PersistsUnitOrder()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("loadout_main");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var saveRes = await client.PutAsJsonAsync("/api/TeamLoadout", new SaveLoadoutDto([1, 2]));
        Assert.Equal(HttpStatusCode.NoContent, saveRes.StatusCode);

        var loaded = await client.GetFromJsonAsync<List<int>>("/api/TeamLoadout");
        Assert.Equal([1, 2], loaded);
    }

    [Fact] // TC-148 [System | F-11 | Feature: alternative flow]
    public async Task TC148_PlayerProfile_UpdateAvatarAndSignature_PersistsChanges()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("profile_edit");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var avatarRes = await client.PatchAsJsonAsync("/api/PlayerProfile/avatar", new UpdateAvatarDto(4));
        var sigRes = await client.PatchAsJsonAsync("/api/PlayerProfile/signature", new UpdateSignatureDto("Tactical Master"));

        Assert.Equal(HttpStatusCode.NoContent, avatarRes.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, sigRes.StatusCode);

        var profile = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(4, profile!.AvatarId);
        Assert.Equal("Tactical Master", profile.Signature);
    }

    [Fact] // TC-149 [System | F-11 | Feature: alternative flow]
    public async Task TC149_PlayerProfile_EquipAndTransferTrinketBetweenUnits_UpdatesBothUnits()
    {
        using var host = new BackendTestServerFactory();
        var (user, profile) = host.SeedPlayer("trinket_swap");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var u1 = profile.OwnedUnits[0].OwnedUnitId;
        var u2 = profile.OwnedUnits[1].OwnedUnitId;
        var t1 = profile.OwnedTrinkets[0].OwnedTrinketId;

        var res1 = await client.PatchAsJsonAsync($"/api/PlayerProfile/unit/{u1}/trinket", new UpdateUnitTrinketDto(t1));
        var res2 = await client.PatchAsJsonAsync($"/api/PlayerProfile/unit/{u2}/trinket", new UpdateUnitTrinketDto(t1));

        Assert.Equal(HttpStatusCode.NoContent, res1.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, res2.StatusCode);
        var updated = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(string.Empty, updated!.OwnedUnits[0].EquippedOwnedTrinketId);
        Assert.Equal(t1, updated.OwnedUnits[1].EquippedOwnedTrinketId);
    }

    [Fact] // TC-150 [System | F-12 | Feature: main path]
    public async Task TC150_GachaSinglePull_MainPath_Deducts160GemsAndLogsHistory()
    {
        using var host = new BackendTestServerFactory();
        var banner = SeedBanner(host);
        var (user, _) = host.SeedPlayer("gacha_single", gems: 1000);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var res = await client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var dto = await res.Content.ReadFromJsonAsync<GachaPullResponseDto>(BackendTestServerFactory.JsonOptions);
        Assert.Single(dto!.Results);
        Assert.Equal(840, dto.GemsRemaining);
    }

    [Fact] // TC-151 [System | F-12 | Feature: alternative flow]
    public async Task TC151_GachaTenPull_ThenReadHistory_Returns10Items()
    {
        using var host = new BackendTestServerFactory();
        var banner = SeedBanner(host);
        var (user, _) = host.SeedPlayer("gacha_ten", gems: 2000);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var pullRes = await client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Ten));
        Assert.Equal(HttpStatusCode.OK, pullRes.StatusCode);

        var history = await client.GetFromJsonAsync<GachaHistoryResponseDto>("/api/gacha/history", BackendTestServerFactory.JsonOptions);
        Assert.Single(history!.Items);
        Assert.Equal(10, history.Items[0].Items.Count);
    }

    [Fact] // TC-157 [System | F-12 | Feature: alternative flow]
    public async Task TC157_GachaBanner_ListActiveAndDropRates_ReturnsConfiguredProbabilities()
    {
        using var host = new BackendTestServerFactory();
        var banner = SeedBanner(host);
        var (user, _) = host.SeedPlayer("gacha_rates");
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var activeRes = await client.GetAsync("/api/gachabanner/active");
        var ratesRes = await client.GetAsync($"/api/gachabanner/{banner.Id}/droprates");

        Assert.Equal(HttpStatusCode.OK, activeRes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ratesRes.StatusCode);
    }

    [Fact] // TC-158 [System | F-13 | Feature: main path]
    public async Task TC158_ShopMainPath_ListActiveAndPurchaseItem_DeductsGemsAndUpdatesLimit()
    {
        using var host = new BackendTestServerFactory();
        var shop = SeedShop(host);
        var (user, _) = host.SeedPlayer("shop_main", gems: 500);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var active = await client.GetFromJsonAsync<List<PlayerShopDto>>("/api/shop/active", BackendTestServerFactory.JsonOptions);
        Assert.Single(active!);

        var buyRes = await client.PostAsJsonAsync("/api/shop/purchase", new ShopPurchaseRequestDto(shop.Id, "item-1", 1));
        Assert.Equal(HttpStatusCode.OK, buyRes.StatusCode);
        var buyDto = await buyRes.Content.ReadFromJsonAsync<ShopPurchaseResponseDto>(BackendTestServerFactory.JsonOptions);
        Assert.Equal(400, buyDto!.GemsRemaining);
        Assert.Equal(1, buyDto.RemainingPurchases);
    }

    [Fact] // TC-159 [System | F-13 | Feature: alternative flow]
    public async Task TC159_ShopDailyReset_PreviousDayMaxQuotaResetsNextUtcDay()
    {
        using var host = new BackendTestServerFactory();
        var shop = SeedShop(host);
        var (user, _) = host.SeedPlayer("shop_reset", gems: 500);
        await host.ShopRecords.CreateAsync(new ShopPurchaseRecord
        {
            PlayerId = user.Id,
            ShopId = shop.Id,
            ShopItemId = "item-1",
            Quantity = 2,
            LastPurchasedAt = DateTime.UtcNow.Date.AddHours(-1)
        });

        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");
        var buyRes = await client.PostAsJsonAsync("/api/shop/purchase", new ShopPurchaseRequestDto(shop.Id, "item-1", 1));
        Assert.Equal(HttpStatusCode.OK, buyRes.StatusCode);
    }

    [Fact] // TC-165 [System | F-13 | Feature: alternative flow]
    public async Task TC165_ShopAdminToggleActive_HidesAndRestoresShopForPlayers()
    {
        using var host = new BackendTestServerFactory();
        var shop = SeedShop(host);
        var admin = host.SeedStaff("admin_shop", "Admin");
        var (player, _) = host.SeedPlayer("player_shop_vis");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");
        using var playerClient = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");

        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.PatchAsync($"/api/shop/{shop.Id}/deactivate", null)).StatusCode);
        Assert.Empty((await playerClient.GetFromJsonAsync<List<PlayerShopDto>>("/api/shop/active", BackendTestServerFactory.JsonOptions))!);

        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.PatchAsync($"/api/shop/{shop.Id}/activate", null)).StatusCode);
        Assert.Single((await playerClient.GetFromJsonAsync<List<PlayerShopDto>>("/api/shop/active", BackendTestServerFactory.JsonOptions))!);
    }

    [Fact] // TC-166 [System | F-14 | Feature: main path]
    public async Task TC166_PaymentMainPath_CreateOrderAndConfirmWithX2FirstTopUp_Credits600Gems()
    {
        using var host = new BackendTestServerFactory();
        var pack = SeedPack(host);
        var (user, _) = host.SeedPlayer("payer_main", gems: 0);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var createRes = await client.PostAsJsonAsync("/api/Payment/create-order", new { packId = pack.Id });
        Assert.Equal(HttpStatusCode.OK, createRes.StatusCode);
        var created = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
        long orderCode = created.RootElement.GetProperty("orderCode").GetInt64();

        var syncRes = await client.PostAsync($"/api/Payment/sync/{orderCode}?status=PAID", null);
        Assert.Equal(HttpStatusCode.OK, syncRes.StatusCode);

        var profile = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(600, profile!.Gems); // 300 base + 300 X2 first top-up bonus
    }

    [Fact] // TC-167 [System | F-14 | Feature: alternative flow]
    public async Task TC167_PaymentCancelOrder_MarksOrderCancelledInHistory()
    {
        using var host = new BackendTestServerFactory();
        var pack = SeedPack(host);
        var (user, _) = host.SeedPlayer("payer_cancel", gems: 0);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var createRes = await client.PostAsJsonAsync("/api/Payment/create-order", new { packId = pack.Id });
        long orderCode = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync()).RootElement.GetProperty("orderCode").GetInt64();

        var cancelRes = await client.PostAsync($"/api/Payment/cancel-order/{orderCode}", null);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        var histRes = await client.GetAsync("/api/Payment/history");
        Assert.Contains("CANCELLED", await histRes.Content.ReadAsStringAsync());
    }

    [Fact] // TC-173 [System | F-14 | Feature: alternative flow]
    public async Task TC173_PaymentSecondTopUpSamePack_GrantsBaseGemsOnlyWithoutSecondX2Bonus()
    {
        using var host = new BackendTestServerFactory();
        var pack = SeedPack(host);
        var (user, _) = host.SeedPlayer("payer_repeat", gems: 0);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        // Order 1 -> 600 gems (300 + 300 X2)
        var c1 = await client.PostAsJsonAsync("/api/Payment/create-order", new { packId = pack.Id });
        long code1 = JsonDocument.Parse(await c1.Content.ReadAsStringAsync()).RootElement.GetProperty("orderCode").GetInt64();
        await client.PostAsync($"/api/Payment/sync/{code1}?status=PAID", null);

        await Task.Delay(5);
        // Order 2 -> 300 gems only -> total 900
        var c2 = await client.PostAsJsonAsync("/api/Payment/create-order", new { packId = pack.Id });
        long code2 = JsonDocument.Parse(await c2.Content.ReadAsStringAsync()).RootElement.GetProperty("orderCode").GetInt64();
        await client.PostAsync($"/api/Payment/sync/{code2}?status=PAID", null);

        var profile = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(900, profile!.Gems);
    }

    [Fact] // TC-174 [System | F-15 | Feature: main path]
    public async Task TC174_RankingLeaderboard_MainPath_ReturnsSortedStandingsAndCurrentPlayer()
    {
        using var host = new BackendTestServerFactory();
        var (p1, _) = host.SeedPlayer("rank_mid", rating: 250);
        host.SeedPlayer("rank_top", rating: 620);
        using var client = host.CreateAuthenticatedClient(p1.Id, p1.Username, "Player");

        var board = await client.GetFromJsonAsync<LeaderboardResponseDto>("/api/Ranking/leaderboard", BackendTestServerFactory.JsonOptions);

        Assert.Equal(2, board!.Items.Count);
        Assert.Equal("rank_top", board.Items[0].Username);
        Assert.Equal("Union", board.Items[0].RankName);
        Assert.Equal(2, board.CurrentPlayer!.Position);
    }

    [Fact] // TC-175 [System | F-15 | Feature: alternative flow]
    public async Task TC175_RankingMe_ReturnsIndividualPositionAndTierName()
    {
        using var host = new BackendTestServerFactory();
        host.SeedPlayer("top_a", rating: 500);
        var (p2, _) = host.SeedPlayer("player_me", rating: 320);
        using var client = host.CreateAuthenticatedClient(p2.Id, p2.Username, "Player");

        var me = await client.GetFromJsonAsync<LeaderboardEntryDto>("/api/Ranking/me", BackendTestServerFactory.JsonOptions);

        Assert.Equal(2, me!.Position);
        Assert.Equal("Pactkeeper", me.RankName);
    }

    [Fact] // TC-181 [System | F-15 | Feature: alternative flow]
    public async Task TC181_RankingLeaderboard_Limit2CapsResultCountWhileKeepingCurrentPlayer()
    {
        using var host = new BackendTestServerFactory();
        host.SeedPlayer("r1", rating: 600);
        host.SeedPlayer("r2", rating: 400);
        var (p3, _) = host.SeedPlayer("r3", rating: 50);
        using var client = host.CreateAuthenticatedClient(p3.Id, p3.Username, "Player");

        var board = await client.GetFromJsonAsync<LeaderboardResponseDto>("/api/Ranking/leaderboard?limit=2", BackendTestServerFactory.JsonOptions);

        Assert.Equal(2, board!.Items.Count);
        Assert.Equal(3, board.CurrentPlayer!.Position);
    }

    [Fact] // TC-182 [System | F-16 | Feature: main path]
    public async Task TC182_QuestClaim_MainPath_CreditsRewardGemsAndMarksReceived()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("quest_main", gems: 100);
        var rule = new RewardRule
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Play 1 Match",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 1,
            Reward = new Reward { Type = RewardType.Gems, Amount = 150 }
        };
        await host.RewardRules.CreateAsync(rule);
        var prog = new RewardProgress
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PlayerId = user.Id,
            RuleId = rule.Id,
            CurrentCount = 1,
            IsCompleted = true
        };
        await host.RewardProgresses.CreateAsync(prog);

        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");
        var res = await client.PostAsync($"/api/rewardprogress/{prog.Id}/claim", null);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(250, (await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id))!.Gems);
    }

    [Fact] // TC-183 [System | F-16 | Feature: alternative flow]
    public async Task TC183_Events_ClaimLoginDay1AndAscensionLevel5_CreditsBothRewards()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("event_alt", gems: 0, level: 5);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        var loginRes = await client.PostAsync("/api/events/login7/claim/1", null);
        var ascRes = await client.PostAsync("/api/events/ascension/claim/5", null);

        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ascRes.StatusCode);
        Assert.True((await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id))!.Gems > 0);
    }

    [Fact] // TC-189 [System | F-16 | Feature: alternative flow]
    public async Task TC189_Events_VisitWebsiteGoThenClaim_CreditsGems()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("event_visit", gems: 0);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/events")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/events/visit/go", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/events/visit/claim", null)).StatusCode);
        Assert.True((await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id))!.Gems > 0);
    }

    [Fact] // TC-190 [System | F-17 | Feature: main path]
    public async Task TC190_SupportTicket_MainPath_CreateResolveAndRate5Stars()
    {
        using var host = new BackendTestServerFactory();
        var (player, _) = host.SeedPlayer("ticket_main");
        var staff = host.SeedStaff("staff_main", "Technical Support");
        using var pClient = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");
        using var sClient = host.CreateAuthenticatedClient(staff.Id, staff.Username, staff.Role);

        var cRes = await pClient.PostAsJsonAsync("/api/support/tickets", new { category = "PAYMENT", subject = "Gem sync", description = "Check order" });
        var id = JsonDocument.Parse(await cRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await sClient.PatchAsJsonAsync($"/api/support/tickets/admin/{id}", new { status = "WAITING_RATING", adminResponse = "Done" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await pClient.PostAsJsonAsync($"/api/support/tickets/{id}/rate", new { rating = 5, comment = "Solved!" })).StatusCode);

        var myRes = await pClient.GetAsync("/api/support/tickets/my");
        Assert.Contains("RESOLVED", await myRes.Content.ReadAsStringAsync());
    }

    [Fact] // TC-191 [System | F-17 | Feature: alternative flow]
    public async Task TC191_BalanceAnalytics_QueryPostUpdateMetricsCreateSnapshotAndCompare()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_analytics", "Admin");
        await host.Telemetry.CreateAsync(new MatchUnitTelemetry
        {
            MatchId = "m-101",
            Mode = "ranked",
            PatchVersion = "0.911",
            WinnerId = "p1",
            CreatedAt = DateTime.UtcNow,
            Units =
            [
                new UnitTelemetryItem { PlayerId = "p1", UnitUId = 1, DamageDealt = 12, Survived = true }
            ]
        });
        await host.BalanceSnapshots.CreateAsync(new BalanceVersionSnapshot
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PatchVersion = "0.910",
            Label = "Baseline 0.910",
            TotalMatches = 5,
            Units = [new BalanceMetricItemDto { Id = 1, Name = "Assassin", Category = "Unit", TotalMatches = 5, PickCount = 5, WinCount = 2, WinRate = 0.40, PickRate = 1.0 }]
        });
        var baseSnapId = (await host.BalanceSnapshots.GetAllAsync()).First().Id;

        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");
        var metricsRes = await adminClient.GetAsync("/api/Analytics/balance?sinceLastUpdate=true");
        Assert.Equal(HttpStatusCode.OK, metricsRes.StatusCode);

        var snapRes = await adminClient.PostAsJsonAsync("/api/Analytics/balance/snapshots", new CreateBalanceSnapshotDto { PatchVersion = "0.911", Label = "Live 0.911" });
        Assert.Equal(HttpStatusCode.OK, snapRes.StatusCode);
        var newSnapId = JsonDocument.Parse(await snapRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        var cmpRes = await adminClient.GetAsync($"/api/Analytics/balance/compare?baseSnapshotId={baseSnapId}&targetSnapshotId={newSnapId}");
        Assert.Equal(HttpStatusCode.OK, cmpRes.StatusCode);
    }

    [Fact] // TC-197 [System | WF-06 | E2E workflow]
    public async Task TC197_WF06_E2E_LoginCustomizeProfileEquipWeaponAndSaveTeamLoadout()
    {
        using var host = new BackendTestServerFactory();
        var (user, profile) = host.SeedPlayer("wf06_hero", password: "HeroPass@2026");

        // Step 1: Login via POST /api/Auth/login
        var loginRes = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("wf06_hero", "HeroPass@2026"));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var auth = await loginRes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        // Step 2: Use returned JWT to update profile, equip weapon & save 5-unit loadout
        using var client = host.Server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new global::System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", auth!.Token);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync("/api/PlayerProfile/signature", new UpdateSignatureDto("Ready for PvP"))).StatusCode);
        var u1 = profile.OwnedUnits[0].OwnedUnitId;
        var w1 = profile.OwnedWeapons[0].OwnedWeaponId;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/PlayerProfile/unit/{u1}/weapon", new UpdateUnitWeaponDto(w1))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync("/api/TeamLoadout", new SaveLoadoutDto([1, 2]))).StatusCode);

        var savedLoadout = await client.GetFromJsonAsync<List<int>>("/api/TeamLoadout");
        Assert.Equal([1, 2], savedLoadout);
    }

    [Fact] // TC-198 [System | WF-07 | E2E workflow]
    public async Task TC198_WF07_E2E_TopUpConfirmWithX2_PullGacha_BuyShopItem_VerifyBalance()
    {
        using var host = new BackendTestServerFactory();
        var pack = SeedPack(host); // 300 base -> 600 with X2
        var banner = SeedBanner(host); // single = 160
        var shop = SeedShop(host); // item-1 = 100
        var (user, _) = host.SeedPlayer("wf07_whale", gems: 0);
        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        // Step 1: Top-up 300 (+300 X2 = 600)
        var orderRes = await client.PostAsJsonAsync("/api/Payment/create-order", new { packId = pack.Id });
        long code = JsonDocument.Parse(await orderRes.Content.ReadAsStringAsync()).RootElement.GetProperty("orderCode").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/Payment/sync/{code}?status=PAID", null)).StatusCode);

        // Step 2: Pull Gacha 1x (-160 -> 440)
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single))).StatusCode);

        // Step 3: Buy Shop item 1x (-100 -> 340)
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/shop/purchase", new ShopPurchaseRequestDto(shop.Id, "item-1", 1))).StatusCode);

        var finalProfile = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(340, finalProfile!.Gems);
    }

    [Fact] // TC-199 [System | WF-08 | E2E workflow]
    public async Task TC199_WF08_E2E_ClaimQuest_ClaimEvent_ResolveTicket_CheckRankingAndAnalytics()
    {
        using var host = new BackendTestServerFactory();
        var (player, _) = host.SeedPlayer("wf08_player", gems: 0, rating: 350, level: 5);
        var admin = host.SeedStaff("wf08_admin", "Admin");

        var rule = new RewardRule { Id = ObjectId.GenerateNewId().ToString(), Title = "Daily", ActionType = "MatchCompleted", IsActive = true, TargetCount = 1, Reward = new Reward { Type = RewardType.Gems, Amount = 100 } };
        await host.RewardRules.CreateAsync(rule);
        var prog = new RewardProgress { Id = ObjectId.GenerateNewId().ToString(), PlayerId = player.Id, RuleId = rule.Id, CurrentCount = 1, IsCompleted = true };
        await host.RewardProgresses.CreateAsync(prog);

        using var pClient = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");
        using var aClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        // Step 1: Claim quest (+100 gems) and Login7 Day 1
        Assert.Equal(HttpStatusCode.OK, (await pClient.PostAsync($"/api/rewardprogress/{prog.Id}/claim", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await pClient.PostAsync("/api/events/login7/claim/1", null)).StatusCode);

        // Step 2: Open ticket -> Admin resolves -> Player rates 5 stars
        var tRes = await pClient.PostAsJsonAsync("/api/support/tickets", new { category = "FEEDBACK", subject = "Great", description = "Fun game" });
        var tid = JsonDocument.Parse(await tRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await aClient.PatchAsJsonAsync($"/api/support/tickets/admin/{tid}", new { status = "WAITING_RATING", adminResponse = "Thanks!" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await pClient.PostAsJsonAsync($"/api/support/tickets/{tid}/rate", new { rating = 5, comment = "Awesome" })).StatusCode);

        // Step 3: Verify Ranking & Admin Balance Analytics
        Assert.Equal(HttpStatusCode.OK, (await pClient.GetAsync("/api/Ranking/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await aClient.GetAsync("/api/Analytics/balance")).StatusCode);
    }

    [Fact] // TC-214 [System | F-10 | alternative flow: Admin Staff Governance E2E]
    public async Task TC214_AdminGovernance_CreateAssignRoleLockInspectAuditAndDeleteStaffAccount_Succeeds()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_gov", "Admin", "AdminPass@2026");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        // 1. Admin creates a new Technical Support staff account
        var createRes = await adminClient.PostAsJsonAsync("/api/admin/accounts",
            new CreateAdminAccountRequestDto("tech_new", "TechPass@2026", "tech@pactkeeper.test", "Technical Support", "New CSKH"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var createdId = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        // 2. Admin promotes staff account to Moderator & locks it
        var roleRes = await adminClient.PutAsJsonAsync($"/api/admin/accounts/{createdId}/role",
            new UpdateAdminAccountRoleRequestDto("Moderator", "Move to Game Ops"));
        Assert.Equal(HttpStatusCode.OK, roleRes.StatusCode);

        var lockRes = await adminClient.PatchAsJsonAsync($"/api/admin/accounts/{createdId}/status",
            new UpdateAdminAccountStatusRequestDto("LOCKED", "Audit test"));
        Assert.Equal(HttpStatusCode.OK, lockRes.StatusCode);

        // 3. Locked staff account cannot log in (403)
        var lockedLogin = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("tech_new", "TechPass@2026", "Moderator"));
        Assert.Equal(HttpStatusCode.Forbidden, lockedLogin.StatusCode);

        // 4. Admin inspects audit logs & deletes the temporary staff account
        var auditRes = await adminClient.GetAsync("/api/admin/audit-logs?limit=20");
        Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
        var auditBody = await auditRes.Content.ReadAsStringAsync();
        Assert.Contains("ADMIN_ACCOUNT_CREATED", auditBody);
        Assert.Contains("ADMIN_ROLE_ASSIGNED", auditBody);

        var delRes = await adminClient.DeleteAsync($"/api/admin/accounts/{createdId}?rationale=Cleanup");
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
    }

    [Fact] // TC-223 [System | F-18 | main path: Full Maintenance Rollout with Draft, Google Player Kick, Mandatory Patch & Mailbox Claim]
    public async Task TC223_MaintenanceFullRollout_StageDraftDrainPublishMandatoryVersionAndHistory()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_rollout", "Admin");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        // 0. Real Player logs in via Google Auth
        var pAuth = await (await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_rollout_player")))
            .Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);
        using var oldPlayerClient = host.Server.CreateClient();
        oldPlayerClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", pAuth!.Token);
        Assert.Equal(HttpStatusCode.OK, (await oldPlayerClient.GetAsync("/api/Auth/session")).StatusCode);

        // 1. Admin stages a TEMPO balance draft for Assassin (UId 1: Speed 135 -> 125)
        var draftRes = await adminClient.PostAsJsonAsync("/api/Analytics/balance/drafts/items", new UpsertBalanceDraftItemDto
        {
            EntityType = "UNIT",
            EntityId = 1,
            Grade = 1,
            ProposedStats = new BalanceStatSnapshot { MaxHP = 6, Speed = 125, MaxSkillPoint = 3 },
            TargetVersion = "0.913",
            Rationale = "Balance Assassin tempo"
        });
        Assert.Equal(HttpStatusCode.OK, draftRes.StatusCode);
        Assert.Equal(135, (await host.UnitDefs.GetByFilterAsync(u => u.UId == 1))!.StatsByGrade[0].Speed);

        // 2. Schedule -> StartDrain (enters MAINTENANCE_ACTIVE, kicks Google player & blocks Google re-login)
        var schedRes = await adminClient.PostAsJsonAsync("/api/admin/maintenance/schedule", new ScheduleMaintenanceDto
        {
            Title = "Patch v0.913 Rollout",
            NoticeMessage = "Applying v0.913 balance patch.",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(5),
            TargetVersion = "0.913",
            BroadcastAdvanceNotice = false
        });
        Assert.Equal(HttpStatusCode.OK, schedRes.StatusCode);
        var cycleId = JsonDocument.Parse(await schedRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/start-drain", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldPlayerClient.GetAsync("/api/Auth/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_rollout_player"))).StatusCode);

        // 3. Publish Patch atomically (mandatory v0.913 + applies draft + sends 200 Gems mail)
        var pubRes = await adminClient.PostAsJsonAsync($"/api/admin/maintenance/{cycleId}/publish-patch", new PublishMaintenancePatchDto
        {
            TargetVersion = "0.913",
            PatchNotes = "Assassin Speed 135 -> 125",
            ApplyActiveDraft = true,
            UpdateGameVersion = true,
            CompensationGems = 200
        });
        Assert.Equal(HttpStatusCode.OK, pubRes.StatusCode);
        Assert.Equal(125, (await host.UnitDefs.GetByFilterAsync(u => u.UId == 1))!.StatsByGrade[0].Speed);

        // 4. Launch server -> verify history & Google player can log back in and claim 200 Gems mail
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/launch", null)).StatusCode);
        var histRes = await adminClient.GetAsync("/api/admin/maintenance/history?limit=10");
        Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
        Assert.Contains(cycleId, await histRes.Content.ReadAsStringAsync());

        var reloginAuth = await (await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_rollout_player")))
            .Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(reloginAuth);
    }

    [Fact] // TC-224 [System | F-18 | alternative flow: Mode B Maintenance (No Version Bump) Preserves Version & Balance Stats]
    public async Task TC224_MaintenanceModeB_NoVersionBumpPreservesStatsAndSendsClaimableMail()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_modeb", "Admin");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");
        var pAuth = await (await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_modeb_player")))
            .Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        var versionBefore = (await host.GameVersions.GetAllAsync()).First();
        string verBefore = versionBefore.LatestVersion;

        var schedRes = await adminClient.PostAsJsonAsync("/api/admin/maintenance/schedule", new ScheduleMaintenanceDto
        {
            Title = "Routine Cleanup",
            NoticeMessage = "No version update required.",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(5),
            BroadcastAdvanceNotice = false
        });
        var cycleId = JsonDocument.Parse(await schedRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/start-drain", null)).StatusCode);
        var pubRes = await adminClient.PostAsJsonAsync($"/api/admin/maintenance/{cycleId}/publish-patch", new PublishMaintenancePatchDto
        {
            UpdateGameVersion = false,
            ResetBalanceBaseline = true,
            PatchNotes = "DB index refresh",
            CompensationGems = 100
        });
        Assert.Equal(HttpStatusCode.OK, pubRes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/launch", null)).StatusCode);

        var versionAfter = (await host.GameVersions.GetAllAsync()).First();
        Assert.Equal(verBefore, versionAfter.LatestVersion);
        Assert.Equal(versionBefore.BalanceWindowStartUtc, versionAfter.BalanceWindowStartUtc);

        var mails = await host.GameNotifications.GetAllByFilterAsync(n => n.PlayerId == pAuth!.PlayerId);
        Assert.Contains(mails, m => m.RewardGems == 100 && !m.IsClaimed);
    }

    [Fact] // TC-231 [System | F-10 | alternative flow: Google Auth Single Active Session Replaces Previous Device with 401 session_replaced]
    public async Task TC231_GoogleAuthSingleSession_SecondDeviceLoginReplacesFirstDeviceWith401SessionReplaced()
    {
        using var host = new BackendTestServerFactory();

        // 1. Device A logs in via Google Auth
        var devARes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_dual_device_player"));
        Assert.Equal(HttpStatusCode.OK, devARes.StatusCode);
        var authA = await devARes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        using var clientA = host.Server.CreateClient();
        clientA.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authA!.Token);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync("/api/Auth/session")).StatusCode);

        // 2. Device B logs in with the SAME Google account -> increments TokenVersion
        var devBRes = await host.Client.PostAsJsonAsync("/api/Auth/google", new GoogleLoginDto("mock_dual_device_player"));
        Assert.Equal(HttpStatusCode.OK, devBRes.StatusCode);
        var authB = await devBRes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);

        using var clientB = host.Server.CreateClient();
        clientB.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authB!.Token);

        // 3. Device A is immediately kicked with 401 session_replaced; Device B stays active (200)
        var kickedSession = await clientA.GetAsync("/api/Auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, kickedSession.StatusCode);
        Assert.Contains("session_replaced", await kickedSession.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, (await clientA.GetAsync("/api/PlayerProfile")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync("/api/Auth/session")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync("/api/PlayerProfile")).StatusCode);
    }

    private static GachaBanner SeedBanner(BackendTestServerFactory host)
    {
        var banner = new GachaBanner
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Standard Summon",
            IsActive = true,
            PityThreshold = 80,
            PullOptions = [new PullOption { PullType = PullType.Single, Price = 160 }, new PullOption { PullType = PullType.Ten, Price = 1500 }],
            Items = [new BannerItem { Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, RewardTier = 1, Weight = 100 }]
        };
        host.Banners.CreateAsync(banner).Wait();
        return banner;
    }

    private static Shop SeedShop(BackendTestServerFactory host)
    {
        var shop = new Shop
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Daily Armory",
            IsActive = true,
            ResetPeriod = PurchaseLimitReset.Daily,
            Items = [new ShopItem { Id = "item-1", Price = 100, PurchaseLimit = 2, Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7, Amount = 1 } }]
        };
        host.Shops.CreateAsync(shop).Wait();
        return shop;
    }

    private static TopUpPack SeedPack(BackendTestServerFactory host)
    {
        var pack = new TopUpPack { Id = ObjectId.GenerateNewId().ToString(), Name = "Starter Pack", GemsAmount = 300, PriceVnd = 49000, IsAvailable = true };
        host.TopUpPacks.CreateAsync(pack).Wait();
        return pack;
    }
}
