using GameInventoryApi.Controllers;
using GameInventoryApi.Data;
using GameInventoryApi.DTOs;
using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Moq;
using ActionModel = GameInventoryApi.Models.Action;

namespace GameInventoryApi.Tests.Unit;

/// <summary>FN-33: daily / weekly quests, unclaimed rewards by mail, deleting mails.</summary>
public class FN33_QuestCycleAndMailDeleteTests
{
    private readonly InMemoryMongoRepository<RewardRule> _rules;
    private readonly InMemoryMongoRepository<RewardProgress> _progress = new();
    private readonly InMemoryMongoRepository<GameNotification> _mails = new();
    private readonly InMemoryMongoRepository<PlayerProfile> _profiles =
        new([new PlayerProfile { PlayerId = "p1", Username = "p1", Gems = 100 }]);
    private readonly GameNotificationService _mailbox;
    private readonly RewardProgressService _quests;
    private readonly RewardEvaluationService _evaluation;
    private readonly RewardRule _dailyFinish, _dailyWin, _weeklyWin;

    public FN33_QuestCycleAndMailDeleteTests()
    {
        var seeded = SeedData.RepeatingQuests();
        _rules = new(seeded);
        (_dailyFinish, _dailyWin, _weeklyWin) = (seeded[0], seeded[1], seeded[2]);
        _mailbox = new(_mails, _profiles);

        var profileService = new Mock<IPlayerProfileService>();
        profileService.Setup(s => s.GetByFilterAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>>()))
            .Returns((System.Linq.Expressions.Expression<Func<PlayerProfile, bool>> f) => _profiles.GetByFilterAsync(f));
        _quests = new(_progress, _rules, new InMemoryMongoRepository<StoryProgress>(), Mock.Of<IChapterConfigService>(),
            profileService.Object, _profiles, _mailbox);

        var proxy = new Mock<IClientProxy>();
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Group(It.IsAny<string>())).Returns(proxy.Object);
        var hub = new Mock<IHubContext<LobbyHub>>();
        hub.Setup(h => h.Clients).Returns(clients.Object);
        _evaluation = new(_rules, _progress, _mailbox, hub.Object);
    }

    private Task WinAsync() => _evaluation.EvaluateAsync(new ActionModel
    {
        PlayerId = "p1", ActionType = "MatchResult", Facts = new() { ["won"] = true }
    });

    private async Task<RewardProgress> OfAsync(RewardRule rule) =>
        (await _progress.GetAllByFilterAsync(p => p.RuleId == rule.Id)).Single();

    private async Task<int> GemsAsync() => (await _profiles.GetByFilterAsync(p => p.PlayerId == "p1"))!.Gems;

    private async Task MoveBackAsync(int days)
    {
        foreach (var p in await _progress.GetAllAsync()) p.CycleStart = p.CycleStart!.Value.AddDays(-days);
    }

    [Theory]
    [InlineData("2026-12-28T00:00:00Z", "2026-12-28", 86400)] // Monday
    [InlineData("2026-12-29T23:59:59Z", "2026-12-28", 1)]     // Tuesday
    [InlineData("2027-01-03T12:00:00Z", "2026-12-28", 43200)] // Sunday, over new year
    public void Cycle_StartsAtMidnightAndOnMonday(string at, string monday, int secondsLeftToday)
    {
        var now = DateTime.Parse(at).ToUniversalTime();
        Assert.Equal(now.Date, QuestCycle.Start(PurchaseLimitReset.Daily, now));
        Assert.Equal(DateTime.Parse(monday), QuestCycle.Start(PurchaseLimitReset.Weekly, now));
        Assert.Equal(secondsLeftToday, QuestCycle.SecondsUntilReset(PurchaseLimitReset.Daily, now));
        Assert.Equal(0, QuestCycle.SecondsUntilReset(PurchaseLimitReset.Lifetime, now));
    }

    [Fact]
    public async Task NewDay_ReusesTheRecord_AndSendsUnclaimedGemsOnceInOneMail()
    {
        await WinAsync();
        Assert.Empty(await _mails.GetAllAsync()); // daily quests leave no "Quest Completed" notice
        int records = (await _progress.GetAllAsync()).Count;
        await MoveBackAsync(1);
        (await OfAsync(_weeklyWin)).CycleStart = QuestCycle.Start(PurchaseLimitReset.Weekly, DateTime.UtcNow);

        await Task.WhenAll(_quests.RollOverAsync("p1"), _quests.RollOverAsync("p1"));
        await _quests.GetByPlayerIdAsync("p1");

        var mail = Assert.Single(await _mails.GetAllAsync());
        Assert.Equal(100, mail.RewardGems); // 50 + 50
        Assert.Equal(DateTime.UtcNow.Date.AddDays(7), mail.ExpiresAt);
        Assert.Equal(records, (await _progress.GetAllAsync()).Count);
        Assert.Equal(0, (await OfAsync(_dailyWin)).CurrentCount);
        Assert.False((await OfAsync(_dailyWin)).IsCompleted);
        Assert.Equal(1, (await OfAsync(_weeklyWin)).CurrentCount); // the week goes on

        await WinAsync(); // and it can be finished again today
        Assert.True((await OfAsync(_dailyWin)).IsCompleted);
    }

    [Fact]
    public async Task NewDay_ClaimedOrUnfinishedOrTooOld_SendsNothing()
    {
        await WinAsync();
        Assert.True((await _quests.ClaimAsync("p1", (await OfAsync(_dailyWin)).Id)).Success);
        await MoveBackAsync(8); // the unclaimed one ran out of its 7 days, the week was not finished
        await _quests.RollOverAsync("p1");
        Assert.Empty(await _mails.GetAllAsync());
        Assert.False((await OfAsync(_dailyWin)).IsReceived);
    }

    [Fact]
    public async Task Claim_TwiceAtOnce_PaysOnce_AndOldDayCannotBeClaimed()
    {
        await WinAsync();
        string id = (await OfAsync(_dailyWin)).Id;
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => _quests.ClaimAsync("p1", id))));
        Assert.Equal(1, results.Count(r => r.Success));
        Assert.Equal(150, await GemsAsync());

        await MoveBackAsync(1);
        Assert.False((await _quests.ClaimAsync("p1", (await OfAsync(_dailyFinish)).Id)).Success);
        Assert.Equal(150, await GemsAsync()); // it is in the mail instead
        Assert.Equal(50, Assert.Single(await _mails.GetAllAsync()).RewardGems);
    }

    [Fact]
    public async Task RewardMail_PaysOnce_NotAfterExpiry()
    {
        var mail = await _mailbox.CreateGameNotificationAsync("p1", QuestCycle.MailType, "t", "m", DateTime.UtcNow.AddDays(1), 50);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => _mailbox.ClaimMaintenanceRewardAsync("p1", mail.Id))));
        Assert.Equal(1, results.Count(r => r.Success && !r.AlreadyClaimed));
        Assert.Equal(150, await GemsAsync());
        Assert.True(Assert.Single(await _mailbox.GetPlayerGameNotificationsAsync("p1")).IsClaimed);
        Assert.Empty((await _profiles.GetByFilterAsync(p => p.PlayerId == "p1"))!.ClaimedMaintenanceNotificationIds);

        var late = await _mailbox.CreateGameNotificationAsync("p1", QuestCycle.MailType, "t", "m", DateTime.UtcNow.AddSeconds(-1), 50);
        Assert.False((await _mailbox.ClaimMaintenanceRewardAsync("p1", late.Id)).Success);
        Assert.Equal(150, await GemsAsync());
    }

    [Fact]
    public async Task Delete_KeepsUnclaimedRewards_AndOtherPlayersMails()
    {
        var gift = await _mailbox.CreateGameNotificationAsync("p1", QuestCycle.MailType, "gift", "m", null, 50);
        var other = await _mailbox.CreateGameNotificationAsync("p2", "System", "theirs", "m");
        var note = await _mailbox.CreateGameNotificationAsync("p1", "System", "note", "m");
        var all = await _mailbox.CreateGameNotificationAsync(null, "Announcement", "all", "m");

        Assert.NotNull(await _mailbox.DeleteAsync("p1", gift.Id));
        Assert.NotNull(await _mailbox.DeleteAsync("p1", other.Id));
        Assert.Null(await _mailbox.DeleteAsync("p1", note.Id));
        Assert.Null(await _mailbox.DeleteAsync("p1", all.Id));

        Assert.Equal("gift", Assert.Single(await _mailbox.GetPlayerGameNotificationsAsync("p1")).Title);
        Assert.Equal(2, (await _mailbox.GetPlayerGameNotificationsAsync("p2")).Count);
        Assert.Null(await _mails.GetByIdAsync(note.Id));
    }

    [Fact]
    public async Task DeleteRead_LeavesUnreadAndUnclaimed()
    {
        var gift = await _mailbox.CreateGameNotificationAsync("p1", QuestCycle.MailType, "gift", "m", null, 50);
        var read = await _mailbox.CreateGameNotificationAsync("p1", "System", "read", "m");
        await _mailbox.CreateGameNotificationAsync("p1", "System", "unread", "m");
        await _mailbox.MarkAsReadAsync("p1", gift.Id);
        await _mailbox.MarkAsReadAsync("p1", read.Id);

        Assert.Equal(1, await _mailbox.DeleteReadAsync("p1"));
        Assert.Equal(["gift", "unread"], (await _mailbox.GetPlayerGameNotificationsAsync("p1")).Select(m => m.Title).Order());
    }

    [Fact]
    public async Task DeletedMaintenanceMail_IsNotPaidAgainOnRetry()
    {
        var mail = await _mailbox.UpsertMaintenanceNotificationAsync("p1", "c1", "Maintenance", "t", "m", rewardGems: 200);
        await _mailbox.ClaimMaintenanceRewardAsync("p1", mail.Id);
        Assert.Null(await _mailbox.DeleteAsync("p1", mail.Id));
        Assert.Empty(await _mailbox.GetPlayerGameNotificationsAsync("p1"));

        var retry = await _mailbox.UpsertMaintenanceNotificationAsync("p1", "c1", "Maintenance", "t", "m", rewardGems: 200);
        Assert.True((await _mailbox.ClaimMaintenanceRewardAsync("p1", retry.Id)).AlreadyClaimed);
        Assert.Equal(300, await GemsAsync());
    }

    [Fact]
    public async Task AdminRules_RepeatingQuestsOnlyGiveGems_AndOldPanelKeepsThePeriod()
    {
        var controller = new RewardRuleController(new RewardRuleService(_rules), _quests);
        CreateRewardRuleDto Create(string action, RewardType type) => new(action, [], null, 1,
            new RewardDto(type, 1, 0, 1), "t", "d", PurchaseLimitReset.Daily);

        Assert.IsType<BadRequestObjectResult>((await controller.Create(Create("MatchResult", RewardType.Weapon))).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.Create(Create("StoryProgress", RewardType.Gems))).Result);
        Assert.IsType<CreatedAtActionResult>((await controller.Create(Create("MatchResult", RewardType.Gems))).Result);

        await controller.Update(_dailyWin.Id, new UpdateRewardRuleDto("MatchResult", [], null, 1, new RewardDto(RewardType.Gems, 0, 0, 60)));
        Assert.Equal(PurchaseLimitReset.Daily, (await _rules.GetByIdAsync(_dailyWin.Id))!.ResetPeriod);
    }
}
