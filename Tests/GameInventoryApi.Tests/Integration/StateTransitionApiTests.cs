using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.Integration;

/// <summary>
/// API State Transition tests (TR-05 .. TR-10).
/// Every test verifies both valid entity lifecycle transitions and forbidden/invalid transitions rejected by the API.
/// </summary>
public class StateTransitionApiTests
{
    [Fact] // TC-200 [Integration | TR-05 | State transition]
    public async Task TC200_TR05_AccountStatus_ActiveToBannedBlocksLogin_UnbanRestoresLogin()
    {
        using var host = new BackendTestServerFactory();
        var staff = host.SeedStaff("staff_lifecycle", "Moderator", "ModPass@123", status: "ACTIVE", isBanned: false);

        // 1. Active -> login succeeds (200)
        var res1 = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("staff_lifecycle", "ModPass@123"));
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);

        // 2. Active -> Banned -> login rejected (403)
        staff.IsBanned = true;
        await host.Users.UpdateAsync(staff.Id, staff);
        var res2 = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("staff_lifecycle", "ModPass@123"));
        Assert.Equal(HttpStatusCode.Forbidden, res2.StatusCode);

        // 3. Banned -> Active (Unban) -> login restored (200)
        staff.IsBanned = false;
        await host.Users.UpdateAsync(staff.Id, staff);
        var res3 = await host.Client.PostAsJsonAsync("/api/Auth/login", new LoginDto("staff_lifecycle", "ModPass@123"));
        Assert.Equal(HttpStatusCode.OK, res3.StatusCode);
    }

    [Fact] // TC-201 [Integration | TR-06 | State transition]
    public async Task TC201_TR06_PurchaseOrder_PendingToConfirmedSucceeds_ConfirmedToCancelledRejected()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("payer_tr06", gems: 0);
        await host.PurchaseOrders.CreateAsync(new PurchaseOrder
        {
            OrderCode = 888001,
            PlayerId = user.Id,
            GemsAmount = 300,
            Amount = 49000,
            Status = PurchaseOrderStatus.Pending
        });

        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        // Valid: Pending -> Confirmed via sync
        var confirmRes = await client.PostAsync("/api/Payment/sync/888001?status=PAID", null);
        Assert.Equal(HttpStatusCode.OK, confirmRes.StatusCode);
        var orderAfterConfirm = await host.PurchaseOrders.GetByFilterAsync(o => o.OrderCode == 888001);
        Assert.Equal(PurchaseOrderStatus.Confirmed, orderAfterConfirm!.Status);

        // Forbidden: Confirmed -> Cancelled must be rejected (400)
        var cancelRes = await client.PostAsync("/api/Payment/cancel-order/888001", null);
        Assert.Equal(HttpStatusCode.BadRequest, cancelRes.StatusCode);
        var orderAfterReject = await host.PurchaseOrders.GetByFilterAsync(o => o.OrderCode == 888001);
        Assert.Equal(PurchaseOrderStatus.Confirmed, orderAfterReject!.Status);
    }

    [Fact] // TC-202 [Integration | TR-07 | State transition]
    public async Task TC202_TR07_GachaPity_79To80TriggersFeaturedAndResetsTo0_LowGemsKeepsState()
    {
        using var host = new BackendTestServerFactory();
        var banner = new GachaBanner
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Pity Test Banner",
            IsActive = true,
            PityThreshold = 80,
            PullOptions = [new PullOption { PullType = PullType.Single, Price = 160 }],
            Items =
            [
                new BannerItem { Reward = new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, RewardTier = 1, Weight = 99 },
                new BannerItem { Reward = new Reward { Type = RewardType.Unit, DefinitionId = 3, ClassId = 3 }, RewardTier = 3, Weight = 1, IsFeatured = true }
            ]
        };
        await host.Banners.CreateAsync(banner);

        var (user, profile) = host.SeedPlayer("pity_player", gems: 160);
        profile.GachaPityByBanner[banner.Id] = new GachaPityState { PullsSinceRare = 79, GuaranteedFeatured = true };
        await host.Profiles.UpdateAsync(profile.Id, profile);

        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        // Valid transition: 79 -> 80 guarantees featured unit and resets pity to 0
        var pullRes = await client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single));
        Assert.Equal(HttpStatusCode.OK, pullRes.StatusCode);
        var updated = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(0, updated!.GachaPityByBanner[banner.Id].PullsSinceRare);
        Assert.Equal(0, updated.Gems);

        // The banner list carries the caller's own counter; a guest gets 0
        updated.GachaPityByBanner[banner.Id] = new GachaPityState { PullsSinceRare = 12, GuaranteedFeatured = true };
        await host.Profiles.UpdateAsync(updated.Id, updated);
        var mine = (await client.GetFromJsonAsync<List<GachaBannerDto>>("/api/gachabanner/active"))!.Single(b => b.Id == banner.Id);
        Assert.Equal((12, true), (mine.PullsSinceRare, mine.GuaranteedFeatured));
        using var guest = host.Server.CreateClient();
        var theirs = (await guest.GetFromJsonAsync<List<GachaBannerDto>>("/api/gachabanner/active"))!.Single(b => b.Id == banner.Id);
        Assert.Equal((0, false), (theirs.PullsSinceRare, theirs.GuaranteedFeatured));
        updated.GachaPityByBanner[banner.Id] = new GachaPityState();
        await host.Profiles.UpdateAsync(updated.Id, updated);

        // Invalid transition: pulling with 0 gems rejected (400), pity stays 0
        var failRes = await client.PostAsJsonAsync("/api/gacha/pull", new GachaPullRequestDto(banner.Id, PullType.Single));
        Assert.Equal(HttpStatusCode.BadRequest, failRes.StatusCode);
        var afterFail = await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id);
        Assert.Equal(0, afterFail!.GachaPityByBanner[banner.Id].PullsSinceRare);
    }

    [Fact] // TC-203 [Integration | TR-08 | State transition]
    public async Task TC203_TR08_RewardProgress_InProgressCannotClaim_CompletedToClaimedOnceOnly()
    {
        using var host = new BackendTestServerFactory();
        var (user, _) = host.SeedPlayer("quest_tr08", gems: 100);
        var rule = new RewardRule
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "First Victory",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 1,
            Reward = new Reward { Type = RewardType.Gems, Amount = 120 }
        };
        await host.RewardRules.CreateAsync(rule);

        var progress = new RewardProgress
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PlayerId = user.Id,
            RuleId = rule.Id,
            CurrentCount = 0,
            IsCompleted = false,
            IsReceived = false
        };
        await host.RewardProgresses.CreateAsync(progress);

        using var client = host.CreateAuthenticatedClient(user.Id, user.Username, "Player");

        // Forbidden: InProgress -> Claimed rejected (400)
        var earlyClaim = await client.PostAsync($"/api/rewardprogress/{progress.Id}/claim", null);
        Assert.Equal(HttpStatusCode.BadRequest, earlyClaim.StatusCode);

        // Valid: Completed -> Claimed (200)
        progress.CurrentCount = 1;
        progress.IsCompleted = true;
        await host.RewardProgresses.UpdateAsync(progress.Id, progress);

        var okClaim = await client.PostAsync($"/api/rewardprogress/{progress.Id}/claim", null);
        Assert.Equal(HttpStatusCode.OK, okClaim.StatusCode);
        Assert.Equal(220, (await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id))!.Gems);

        // Forbidden: Claimed -> Claimed rejected (400)
        var dupClaim = await client.PostAsync($"/api/rewardprogress/{progress.Id}/claim", null);
        Assert.Equal(HttpStatusCode.BadRequest, dupClaim.StatusCode);
        Assert.Equal(220, (await host.Profiles.GetByFilterAsync(p => p.PlayerId == user.Id))!.Gems);
    }

    [Fact] // TC-204 [Integration | TR-09 | State transition]
    public async Task TC204_TR09_SupportTicket_OpenBlocksRating_WaitingRatingAllowsCsatToResolved()
    {
        using var host = new BackendTestServerFactory();
        var (player, _) = host.SeedPlayer("ticket_tr09");
        var staff = host.SeedStaff("support_tr09", "Technical Support");

        using var playerClient = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");
        using var staffClient = host.CreateAuthenticatedClient(staff.Id, staff.Username, staff.Role);

        // 1. Create ticket (OPEN)
        var createRes = await playerClient.PostAsJsonAsync("/api/support/tickets", new
        {
            category = "BUG",
            subject = "Match disconnect",
            description = "Disconnected at turn 4"
        });
        Assert.Equal(HttpStatusCode.OK, createRes.StatusCode);
        var createdJson = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
        var ticketId = createdJson.RootElement.GetProperty("id").GetString()!;

        // 2. Forbidden: rating while OPEN must be rejected (400)
        var prematureRate = await playerClient.PostAsJsonAsync($"/api/support/tickets/{ticketId}/rate", new { rating = 5, comment = "Early" });
        Assert.Equal(HttpStatusCode.BadRequest, prematureRate.StatusCode);

        // 3. Valid: Staff moves OPEN -> WAITING_RATING (200)
        var adminPatch = await staffClient.PatchAsJsonAsync($"/api/support/tickets/admin/{ticketId}", new
        {
            status = SupportTicketStatus.WaitingRating,
            adminResponse = "Resolved on server."
        });
        Assert.Equal(HttpStatusCode.OK, adminPatch.StatusCode);

        // 4. Valid: Player submits 5-star CSAT -> RESOLVED (200)
        var rateRes = await playerClient.PostAsJsonAsync($"/api/support/tickets/{ticketId}/rate", new { rating = 5, comment = "Great help!" });
        Assert.Equal(HttpStatusCode.OK, rateRes.StatusCode);
        var finalTicket = await host.SupportTickets.GetByIdAsync(ticketId);
        Assert.Equal(SupportTicketStatus.Resolved, finalTicket!.Status);
        Assert.Equal(5, finalTicket.Rating);
    }

    [Fact] // TC-205 [Integration | TR-10 | State transition]
    public async Task TC205_TR10_Friendship_SelfAndDuplicateRejected_PendingToAcceptedSucceeds()
    {
        using var host = new BackendTestServerFactory();
        var (alice, _) = host.SeedPlayer("alice_friend");
        var (bob, _) = host.SeedPlayer("bob_friend");

        using var aliceClient = host.CreateAuthenticatedClient(alice.Id, alice.Username, "Player");
        using var bobClient = host.CreateAuthenticatedClient(bob.Id, bob.Username, "Player");

        // Forbidden: self-friend request rejected (400)
        var selfRes = await aliceClient.PostAsJsonAsync("/api/Friends/request", new SendFriendRequestDto("alice_friend"));
        Assert.Equal(HttpStatusCode.BadRequest, selfRes.StatusCode);

        // Valid: None -> pending (200)
        var sendRes = await aliceClient.PostAsJsonAsync("/api/Friends/request", new SendFriendRequestDto("bob_friend"));
        Assert.Equal(HttpStatusCode.OK, sendRes.StatusCode);

        // Forbidden: duplicate pending request rejected (400)
        var dupRes = await aliceClient.PostAsJsonAsync("/api/Friends/request", new SendFriendRequestDto("bob_friend"));
        Assert.Equal(HttpStatusCode.BadRequest, dupRes.StatusCode);

        // Valid: pending -> accepted by Bob (200)
        var pending = (await host.Friendships.GetAllAsync()).Single();
        var acceptRes = await bobClient.PostAsync($"/api/Friends/requests/{pending.Id}/accept", null);
        Assert.Equal(HttpStatusCode.OK, acceptRes.StatusCode);
        Assert.Equal("accepted", (await host.Friendships.GetByIdAsync(pending.Id))!.Status);
    }

    [Fact] // TC-230 [Integration | TR-11 | State transition: MaintenanceCycle Lifecycle & Forbidden Transitions]
    public async Task TC230_TR11_MaintenanceCycle_ValidLifecycleSucceedsAndForbiddenTransitionsReturn409()
    {
        using var host = new BackendTestServerFactory();
        var admin = host.SeedStaff("admin_tr11", "Admin");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");

        // 1. Schedule -> SCHEDULED
        var schedRes = await adminClient.PostAsJsonAsync("/api/admin/maintenance/schedule", new ScheduleMaintenanceDto
        {
            Title = "TR-11 Lifecycle",
            NoticeMessage = "State transition test",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(10),
            MaxDrainMinutes = 15,
            BroadcastAdvanceNotice = false
        });
        Assert.Equal(HttpStatusCode.OK, schedRes.StatusCode);
        var cycleId = JsonDocument.Parse(await schedRes.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        // 2. Forbidden: PublishPatch while still SCHEDULED -> 409 Conflict
        var earlyPublish = await adminClient.PostAsJsonAsync($"/api/admin/maintenance/{cycleId}/publish-patch", new PublishMaintenancePatchDto
        {
            UpdateGameVersion = false,
            PatchNotes = "Too early"
        });
        Assert.Equal(HttpStatusCode.Conflict, earlyPublish.StatusCode);

        // 3. Valid: SCHEDULED -> MAINTENANCE_ACTIVE (0 active matches drains immediately)
        var drainRes = await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/start-drain", null);
        Assert.Equal(HttpStatusCode.OK, drainRes.StatusCode);
        Assert.Equal("MAINTENANCE_ACTIVE", JsonDocument.Parse(await drainRes.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());

        // 4. Forbidden: Cancel after entering MAINTENANCE_ACTIVE -> 409 Conflict
        var cancelDuringMaint = await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, cancelDuringMaint.StatusCode);

        // 5. Valid: MAINTENANCE_ACTIVE -> COMPLETED via LaunchServer
        var launchRes = await adminClient.PostAsync($"/api/admin/maintenance/{cycleId}/launch", null);
        Assert.Equal(HttpStatusCode.OK, launchRes.StatusCode);
        Assert.Equal("COMPLETED", JsonDocument.Parse(await launchRes.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());
    }
}
