using System.Globalization;
using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using Microsoft.AspNetCore.SignalR;
using Action = GameInventoryApi.Models.Action;

namespace GameInventoryApi.Services;

public class RewardEvaluationService(
    IMongoRepository<RewardRule> ruleRepository,
    IMongoRepository<RewardProgress> progressRepository,
    IGameNotificationService gameNotificationService,
    IHubContext<LobbyHub> lobbyHubContext) : IRewardEvaluationService
{
    public async Task EvaluateAsync(Action action)
    {
        var rules = await ruleRepository.GetAllByFilterAsync(r => r.ActionType == action.ActionType && r.IsActive);

        if (rules.Any(r => r.ResetPeriod != PurchaseLimitReset.Lifetime))
            await QuestCycle.RollOverAsync(action.PlayerId, ruleRepository, progressRepository, gameNotificationService);

        foreach (var rule in rules)
        {
            if (!rule.Conditions.All(c => EvaluateCondition(c, action.Facts)))
                continue;

            var progress = await progressRepository.GetByFilterAsync(
                p => p.PlayerId == action.PlayerId && p.RuleId == rule.Id);

            if (progress == null)
            {
                progress = new RewardProgress
                {
                    PlayerId = action.PlayerId,
                    RuleId = rule.Id,
                    CurrentCount = 0,
                    IsCompleted = false,
                    CycleStart = rule.ResetPeriod == PurchaseLimitReset.Lifetime ? null : QuestCycle.Start(rule.ResetPeriod, DateTime.UtcNow),
                };
                await progressRepository.CreateAsync(progress);
            }

            if (progress.IsCompleted) continue;

            int delta = 1;
            if (rule.AccumulateField != null && action.Facts.TryGetValue(rule.AccumulateField, out var raw))
                delta = Convert.ToInt32(raw);

            int target = Math.Max(1, rule.TargetCount);
            progress.CurrentCount = Math.Min(progress.CurrentCount + delta, target);

            bool newlyCompleted = false;
            if (progress.CurrentCount >= target)
            {
                progress.IsCompleted = true;
                progress.CompletedAt = DateTime.UtcNow;
                newlyCompleted = true;

                // Reward is granted on claim (see RewardProgressController), not here.
            }

            await progressRepository.UpdateAsync(progress.Id, progress);

            if (newlyCompleted)
            {
                await NotifyRewardReadyAsync(action.PlayerId, rule, progress);
            }
        }
    }

    private async Task NotifyRewardReadyAsync(string playerId, RewardRule rule, RewardProgress progress)
    {
        var displayTitle = !string.IsNullOrWhiteSpace(rule.Title) ? rule.Title : rule.ActionType;
        var rewardSummary = rule.Reward.Type == RewardType.Gems
            ? $"{rule.Reward.Amount:N0} Gems"
            : $"{rule.Reward.Type} reward";

        // No saved notice for daily / weekly quests: up to two a day would fill the mailbox
        if (rule.ResetPeriod == PurchaseLimitReset.Lifetime) try
        {
            await gameNotificationService.CreateGameNotificationAsync(
                playerId,
                QuestCycle.MailType,
                "Quest Completed",
                $"\"{displayTitle}\" is complete! Visit Quests to claim your {rewardSummary}.",
                DateTime.UtcNow.AddDays(30)
            );
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RewardEval] Failed to persist completion notification for {playerId} / rule={rule.Id}: {ex.Message}");
        }

        try
        {
            await lobbyHubContext.Clients.Group(playerId).SendAsync("OnRewardReady", new
            {
                progressId = progress.Id,
                ruleId = rule.Id,
                title = displayTitle,
                actionType = rule.ActionType,
                rewardType = rule.Reward.Type.ToString(),
                amount = rule.Reward.Amount,
                completedAt = progress.CompletedAt
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RewardEval] Failed to push SignalR OnRewardReady for {playerId} / rule={rule.Id}: {ex.Message}");
        }
    }

    // Compares a Fact value (int/bool/string, as it round-trips from Mongo) against a RewardCondition.
    private static bool EvaluateCondition(RewardCondition condition, Dictionary<string, object> facts)
    {
        if (!facts.TryGetValue(condition.Field, out var actual) || actual == null)
            return false;

        if (actual is bool actualBool)
        {
            if (!bool.TryParse(condition.Value, out var expectedBool)) return false;
            return condition.Op switch
            {
                "==" => actualBool == expectedBool,
                "!=" => actualBool != expectedBool,
                _ => false,
            };
        }

        if (actual is string actualString)
        {
            return condition.Op switch
            {
                "==" => actualString == condition.Value,
                "!=" => actualString != condition.Value,
                _ => false,
            };
        }

        // Numeric (int/long/double as stored in Mongo)
        if (!double.TryParse(condition.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var expectedNum))
            return false;
        double actualNum = Convert.ToDouble(actual, CultureInfo.InvariantCulture);

        return condition.Op switch
        {
            "==" => actualNum == expectedNum,
            "!=" => actualNum != expectedNum,
            ">" => actualNum > expectedNum,
            ">=" => actualNum >= expectedNum,
            "<" => actualNum < expectedNum,
            "<=" => actualNum <= expectedNum,
            _ => false,
        };
    }
}
