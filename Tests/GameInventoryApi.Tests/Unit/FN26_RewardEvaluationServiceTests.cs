using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Moq;
using ActionModel = GameInventoryApi.Models.Action;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-26: RewardEvaluationService.EvaluateAsync (F-16; BR-26)
/// Tests rule matching on numeric/string/bool facts, progress accumulation, completion notification, and clamping.
/// </summary>
public class FN26_RewardEvaluationServiceTests
{
    private static (RewardEvaluationService Service, InMemoryMongoRepository<RewardProgress> Progresses, Mock<IGameNotificationService> NotifyMock)
        CreateSut(params RewardRule[] rules)
    {
        var ruleRepo = new InMemoryMongoRepository<RewardRule>(rules);
        var progressRepo = new InMemoryMongoRepository<RewardProgress>();
        var notifyMock = new Mock<IGameNotificationService>();
        notifyMock.Setup(n => n.CreateGameNotificationAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<string?>()))
            .ReturnsAsync(new GameNotification());

        var hubMock = new Mock<IHubContext<LobbyHub>>();
        var clientsMock = new Mock<IHubClients>();
        var proxyMock = new Mock<IClientProxy>();
        proxyMock.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        clientsMock.Setup(c => c.Group(It.IsAny<string>())).Returns(proxyMock.Object);
        hubMock.Setup(h => h.Clients).Returns(clientsMock.Object);

        return (new RewardEvaluationService(ruleRepo, progressRepo, notifyMock.Object, hubMock.Object), progressRepo, notifyMock);
    }

    [Fact] // UTCID01 [N] -> TC-184
    public async Task UTCID01_Evaluate_MatchingRuleIncrementsProgressByOne()
    {
        var rule = new RewardRule
        {
            Id = "rule-win3",
            Title = "Win 3 Ranked Matches",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 3,
            Conditions = [new RewardCondition { Field = "isWin", Op = "==", Value = "true" }],
            Reward = new Reward { Type = RewardType.Gems, Amount = 100 }
        };
        var (svc, progresses, notify) = CreateSut(rule);

        await svc.EvaluateAsync(new ActionModel
        {
            PlayerId = "p1",
            ActionType = "MatchCompleted",
            Facts = new Dictionary<string, object> { ["isWin"] = true }
        });

        var p = await progresses.GetByFilterAsync(x => x.PlayerId == "p1" && x.RuleId == "rule-win3");
        Assert.NotNull(p);
        Assert.Equal(1, p!.CurrentCount);
        Assert.False(p.IsCompleted);
        notify.Verify(n => n.CreateGameNotificationAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact] // UTCID02 [B] -> TC-185
    public async Task UTCID02_Evaluate_ReachingExactTargetCount_MarksCompletedAndSendsNotification()
    {
        var rule = new RewardRule
        {
            Id = "rule-pull10",
            Title = "Perform 10 Pulls",
            ActionType = "GachaPull",
            IsActive = true,
            TargetCount = 10,
            AccumulateField = "pullCount",
            Conditions = [new RewardCondition { Field = "pullCount", Op = ">=", Value = "1" }],
            Reward = new Reward { Type = RewardType.Gems, Amount = 160 }
        };
        var (svc, progresses, notify) = CreateSut(rule);

        await svc.EvaluateAsync(new ActionModel
        {
            PlayerId = "p1",
            ActionType = "GachaPull",
            Facts = new Dictionary<string, object> { ["pullCount"] = 10 }
        });

        var p = await progresses.GetByFilterAsync(x => x.PlayerId == "p1" && x.RuleId == "rule-pull10");
        Assert.True(p!.IsCompleted);
        Assert.Equal(10, p.CurrentCount);
        notify.Verify(n => n.CreateGameNotificationAsync("p1", "reward", "Quest Completed", It.IsAny<string>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact] // UTCID03 [B]
    public async Task UTCID03_Evaluate_DeltaExceedingTarget_ClampsCurrentCountToTarget()
    {
        var rule = new RewardRule
        {
            Id = "rule-kills5",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 5,
            AccumulateField = "kills",
            Reward = new Reward { Type = RewardType.Gems, Amount = 50 }
        };
        var (svc, progresses, _) = CreateSut(rule);

        await svc.EvaluateAsync(new ActionModel
        {
            PlayerId = "p1",
            ActionType = "MatchCompleted",
            Facts = new Dictionary<string, object> { ["kills"] = 12 }
        });

        var p = await progresses.GetByFilterAsync(x => x.PlayerId == "p1" && x.RuleId == "rule-kills5");
        Assert.Equal(5, p!.CurrentCount);
        Assert.True(p.IsCompleted);
    }

    [Fact] // UTCID04 [A] -> TC-186
    public async Task UTCID04_Evaluate_InactiveRule_IsIgnored()
    {
        var rule = new RewardRule
        {
            Id = "rule-inactive",
            ActionType = "MatchCompleted",
            IsActive = false,
            TargetCount = 1,
            Reward = new Reward { Type = RewardType.Gems, Amount = 50 }
        };
        var (svc, progresses, _) = CreateSut(rule);

        await svc.EvaluateAsync(new ActionModel { PlayerId = "p1", ActionType = "MatchCompleted" });

        Assert.Empty(await progresses.GetAllAsync());
    }

    [Fact] // UTCID05 [A]
    public async Task UTCID05_Evaluate_MissingFactKey_ConditionFailsAndDoesNotIncrement()
    {
        var rule = new RewardRule
        {
            Id = "rule-mode",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 1,
            Conditions = [new RewardCondition { Field = "mode", Op = "==", Value = "ranked" }],
            Reward = new Reward { Type = RewardType.Gems, Amount = 50 }
        };
        var (svc, progresses, _) = CreateSut(rule);

        await svc.EvaluateAsync(new ActionModel { PlayerId = "p1", ActionType = "MatchCompleted", Facts = new() });

        Assert.Empty(await progresses.GetAllAsync());
    }

    [Fact] // UTCID06 [B]
    public async Task UTCID06_Evaluate_AlreadyCompletedProgress_DoesNotReNotifyOrIncrement()
    {
        var rule = new RewardRule
        {
            Id = "rule-once",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 1,
            Reward = new Reward { Type = RewardType.Gems, Amount = 50 }
        };
        var (svc, progresses, notify) = CreateSut(rule);
        await progresses.CreateAsync(new RewardProgress
        {
            PlayerId = "p1",
            RuleId = "rule-once",
            CurrentCount = 1,
            IsCompleted = true
        });

        await svc.EvaluateAsync(new ActionModel { PlayerId = "p1", ActionType = "MatchCompleted" });

        notify.Verify(n => n.CreateGameNotificationAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact] // UTCID07 [A]
    public async Task UTCID07_Evaluate_UnsupportedOperatorOnStringFact_ReturnsFalse()
    {
        var rule = new RewardRule
        {
            Id = "rule-bad-op",
            ActionType = "MatchCompleted",
            IsActive = true,
            TargetCount = 1,
            Conditions = [new RewardCondition { Field = "mode", Op = ">", Value = "ranked" }],
            Reward = new Reward { Type = RewardType.Gems, Amount = 50 }
        };
        var (svc, progresses, _) = CreateSut(rule);

        await svc.EvaluateAsync(new ActionModel
        {
            PlayerId = "p1",
            ActionType = "MatchCompleted",
            Facts = new Dictionary<string, object> { ["mode"] = "ranked" }
        });

        Assert.Empty(await progresses.GetAllAsync());
    }
}
