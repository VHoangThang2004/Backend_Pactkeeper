using System.Linq.Expressions;
using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.SignalR;
using Moq;
using Xunit;
using Action = GameInventoryApi.Models.Action;

namespace GameInventoryApi.Tests;

public class RewardEvaluationServiceTests
{
    private readonly Mock<IMongoRepository<RewardRule>> _ruleRepo = new();
    private readonly Mock<IMongoRepository<RewardProgress>> _progressRepo = new();
    private readonly Mock<IGameNotificationService> _notifSvc = new();
    private readonly Mock<IHubContext<LobbyHub>> _hubContext = new();
    private readonly Mock<IClientProxy> _clientProxy = new();
    private readonly RewardEvaluationService _sut;

    public RewardEvaluationServiceTests()
    {
        var hubClients = new Mock<IHubClients>();
        hubClients.Setup(c => c.Group(It.IsAny<string>())).Returns(_clientProxy.Object);
        _hubContext.Setup(h => h.Clients).Returns(hubClients.Object);

        _sut = new RewardEvaluationService(_ruleRepo.Object, _progressRepo.Object, _notifSvc.Object, _hubContext.Object);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public async Task UTCID01_EvaluateAsync_MatchingRuleBelowTarget_IncrementsProgressWithoutCompleting()
    {
        var rule = new RewardRule
        {
            Id = "rule-1",
            Title = "Win 3 Matches",
            ActionType = "MatchWin",
            TargetCount = 3,
            IsActive = true,
            Reward = new Reward { Type = RewardType.Gems, Amount = 100 }
        };
        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);
        _progressRepo.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<RewardProgress, bool>>>())).ReturnsAsync((RewardProgress?)null);

        RewardProgress? saved = null;
        _progressRepo.Setup(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<RewardProgress>()))
            .Callback<string, RewardProgress>((_, p) => saved = p)
            .Returns(Task.CompletedTask);

        await _sut.EvaluateAsync(new Action { PlayerId = "p1", ActionType = "MatchWin" });

        Assert.NotNull(saved);
        Assert.Equal(1, saved!.CurrentCount);
        Assert.False(saved.IsCompleted);
        _notifSvc.Verify(n => n.CreateGameNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime?>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "B")]
    public async Task UTCID02_EvaluateAsync_ReachingExactTarget_CompletesAndNotifiesPlayer()
    {
        var rule = new RewardRule
        {
            Id = "rule-2",
            Title = "First Victory",
            ActionType = "MatchWin",
            TargetCount = 2,
            IsActive = true,
            Reward = new Reward { Type = RewardType.Gems, Amount = 150 }
        };
        var progress = new RewardProgress { Id = "prog-2", PlayerId = "p1", RuleId = "rule-2", CurrentCount = 1, IsCompleted = false };

        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);
        _progressRepo.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<RewardProgress, bool>>>())).ReturnsAsync(progress);

        await _sut.EvaluateAsync(new Action { PlayerId = "p1", ActionType = "MatchWin" });

        Assert.Equal(2, progress.CurrentCount);
        Assert.True(progress.IsCompleted);
        Assert.NotNull(progress.CompletedAt);
        _notifSvc.Verify(n => n.CreateGameNotificationAsync("p1", "reward", "Quest Completed", It.Is<string>(s => s.Contains("First Victory")), It.IsAny<DateTime?>()), Times.Once);
        _clientProxy.Verify(c => c.SendCoreAsync("OnRewardReady", It.IsAny<object?[]>(), default), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public async Task UTCID03_EvaluateAsync_AccumulateDeltaExceedsTarget_ClampsToTargetCount()
    {
        var rule = new RewardRule
        {
            Id = "rule-3",
            ActionType = "GachaPull",
            AccumulateField = "pullCount",
            TargetCount = 5,
            IsActive = true
        };
        var progress = new RewardProgress { Id = "prog-3", PlayerId = "p1", RuleId = "rule-3", CurrentCount = 2, IsCompleted = false };

        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);
        _progressRepo.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<RewardProgress, bool>>>())).ReturnsAsync(progress);

        await _sut.EvaluateAsync(new Action
        {
            PlayerId = "p1",
            ActionType = "GachaPull",
            Facts = new Dictionary<string, object> { ["pullCount"] = 10 }
        });

        Assert.Equal(5, progress.CurrentCount);
        Assert.True(progress.IsCompleted);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "N")]
    public async Task UTCID04_EvaluateAsync_AlreadyCompletedRule_IdempotentlySkipped()
    {
        var rule = new RewardRule { Id = "rule-4", ActionType = "MatchWin", TargetCount = 1, IsActive = true };
        var completed = new RewardProgress { Id = "prog-4", PlayerId = "p1", RuleId = "rule-4", CurrentCount = 1, IsCompleted = true };

        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);
        _progressRepo.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<RewardProgress, bool>>>())).ReturnsAsync(completed);

        await _sut.EvaluateAsync(new Action { PlayerId = "p1", ActionType = "MatchWin" });

        _progressRepo.Verify(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<RewardProgress>()), Times.Never);
        _notifSvc.Verify(n => n.CreateGameNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime?>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "N")]
    public async Task UTCID05_EvaluateAsync_MultiTypeConditions_EvaluatesNumericStringAndBool()
    {
        var rule = new RewardRule
        {
            Id = "rule-5",
            ActionType = "MatchEnd",
            TargetCount = 1,
            IsActive = true,
            Conditions =
            [
                new RewardCondition { Field = "mode", Op = "==", Value = "ranked" },
                new RewardCondition { Field = "won", Op = "==", Value = "true" },
                new RewardCondition { Field = "kills", Op = ">=", Value = "3" }
            ]
        };
        var progress = new RewardProgress { Id = "prog-5", PlayerId = "p1", RuleId = "rule-5", CurrentCount = 0 };

        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);
        _progressRepo.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<RewardProgress, bool>>>())).ReturnsAsync(progress);

        await _sut.EvaluateAsync(new Action
        {
            PlayerId = "p1",
            ActionType = "MatchEnd",
            Facts = new Dictionary<string, object> { ["mode"] = "ranked", ["won"] = true, ["kills"] = 4 }
        });

        Assert.True(progress.IsCompleted);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "A")]
    public async Task UTCID06_EvaluateAsync_ConditionMismatchOrMissingFact_SkipsRule()
    {
        var rule = new RewardRule
        {
            Id = "rule-6",
            ActionType = "MatchEnd",
            TargetCount = 1,
            IsActive = true,
            Conditions = [new RewardCondition { Field = "mode", Op = "==", Value = "ranked" }]
        };
        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);

        await _sut.EvaluateAsync(new Action
        {
            PlayerId = "p1",
            ActionType = "MatchEnd",
            Facts = new Dictionary<string, object> { ["mode"] = "casual" }
        });

        _progressRepo.Verify(p => p.CreateAsync(It.IsAny<RewardProgress>()), Times.Never);
        _progressRepo.Verify(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<RewardProgress>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN05")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "A")]
    public async Task UTCID07_EvaluateAsync_NotificationThrows_ProgressStillSavedWithoutCrash()
    {
        var rule = new RewardRule { Id = "rule-7", ActionType = "MatchWin", TargetCount = 1, IsActive = true };
        var progress = new RewardProgress { Id = "prog-7", PlayerId = "p1", RuleId = "rule-7", CurrentCount = 0 };

        _ruleRepo.Setup(r => r.GetAllByFilterAsync(It.IsAny<Expression<Func<RewardRule, bool>>>())).ReturnsAsync([rule]);
        _progressRepo.Setup(p => p.GetByFilterAsync(It.IsAny<Expression<Func<RewardProgress, bool>>>())).ReturnsAsync(progress);
        _notifSvc.Setup(n => n.CreateGameNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime?>()))
            .ThrowsAsync(new InvalidOperationException("Simulated DB timeout"));

        await _sut.EvaluateAsync(new Action { PlayerId = "p1", ActionType = "MatchWin" });

        Assert.True(progress.IsCompleted);
        _progressRepo.Verify(p => p.UpdateAsync("prog-7", progress), Times.Once);
    }
}
