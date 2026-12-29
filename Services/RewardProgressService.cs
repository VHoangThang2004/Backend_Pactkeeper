using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

public class RewardProgressService(
    IMongoRepository<RewardProgress> progressRepository,
    IMongoRepository<RewardRule> ruleRepository,
    IMongoRepository<StoryProgress> storyRepository,
    IChapterConfigService chapterConfigService,
    IPlayerProfileService profileService,
    IMongoRepository<PlayerProfile> profileRepository,
    IGameNotificationService gameNotificationService) : IRewardProgressService
{
    public Task<List<RewardProgress>> GetAllAsync()
        => progressRepository.GetAllAsync();

    public Task RollOverAsync(string playerId)
        => QuestCycle.RollOverAsync(playerId, ruleRepository, progressRepository, gameNotificationService);

    public async Task<List<RewardProgress>> GetByPlayerIdAsync(string playerId)
    {
        await RollOverAsync(playerId);
        var progressList = await progressRepository.GetAllByFilterAsync(p => p.PlayerId == playerId);

        // Reconcile StoryProgress reward rules against the player's actual StoryProgress watermark
        // so chapters completed earlier (before new RewardRules were seeded or via Admin checkpoint update)
        // are accurately reflected as Completed (1 / 1) in 13_Quest.
        var storyRecords = await storyRepository.GetAllByFilterAsync(s => s.PlayerId == playerId);
        if (storyRecords.Count > 0)
        {
            var currentStory = storyRecords
                .OrderByDescending(s => s.ChapterId)
                .ThenByDescending(s => s.SceneId)
                .First();

            int maxCompletedChapterId = currentStory.ChapterId - 1;
            if (currentStory.IsChapterCompleted)
            {
                maxCompletedChapterId = currentStory.ChapterId;
            }
            else if (currentStory.IsCompleted)
            {
                var chapterCfg = await chapterConfigService.GetByChapterIdAsync(currentStory.ChapterId);
                if (chapterCfg?.Scenes != null && !chapterCfg.Scenes.Any(s => s.SceneId > currentStory.SceneId))
                {
                    maxCompletedChapterId = currentStory.ChapterId;
                }
            }

            if (maxCompletedChapterId >= 0)
            {
                var storyRules = await ruleRepository.GetAllByFilterAsync(
                    r => r.ActionType == "StoryProgress" && r.IsActive);

                foreach (var rule in storyRules)
                {
                    var chCond = rule.Conditions?.FirstOrDefault(c =>
                        string.Equals(c.Field, "chapterId", StringComparison.OrdinalIgnoreCase) && c.Op == "==");

                    if (chCond == null || !int.TryParse(chCond.Value, out int ruleChapterId))
                        continue;

                    if (ruleChapterId > maxCompletedChapterId)
                        continue;

                    int target = Math.Max(1, rule.TargetCount);
                    var existing = progressList.FirstOrDefault(p => p.RuleId == rule.Id);
                    if (existing == null)
                    {
                        var backfilled = new RewardProgress
                        {
                            PlayerId = playerId,
                            RuleId = rule.Id,
                            CurrentCount = target,
                            IsCompleted = true,
                            CompletedAt = currentStory.CompletedAt ?? currentStory.UpdatedAt,
                            IsReceived = false,
                        };
                        await progressRepository.CreateAsync(backfilled);
                        progressList.Add(backfilled);
                    }
                    else if (!existing.IsCompleted)
                    {
                        existing.CurrentCount = Math.Max(existing.CurrentCount, target);
                        existing.IsCompleted = true;
                        existing.CompletedAt ??= currentStory.CompletedAt ?? currentStory.UpdatedAt;
                        await progressRepository.UpdateAsync(existing.Id, existing);
                    }
                }
            }
        }

        var allRules = await ruleRepository.GetAllAsync();
        var ruleMap = allRules.ToDictionary(r => r.Id, r => r);

        // Clamp any historical progress records that exceeded TargetCount (e.g. 10 / 5 -> 5 / 5)
        foreach (var prog in progressList)
        {
            if (ruleMap.TryGetValue(prog.RuleId, out var matchedRule))
            {
                int cap = Math.Max(1, matchedRule.TargetCount);
                if (prog.CurrentCount > cap)
                {
                    prog.CurrentCount = cap;
                    if (!prog.IsCompleted)
                    {
                        prog.IsCompleted = true;
                        prog.CompletedAt ??= DateTime.UtcNow;
                    }
                    await progressRepository.UpdateAsync(prog.Id, prog);
                }
            }
        }

        return progressList;
    }

    public async Task<(bool Success, string? Error)> ClaimAsync(string playerId, string progressId)
    {
        await RollOverAsync(playerId);
        var progress = await progressRepository.GetByIdAsync(progressId);
        if (progress == null || progress.PlayerId != playerId)
            return (false, "Reward progress not found.");

        if (!progress.IsCompleted)
            return (false, "Objective not yet completed.");

        if (progress.IsReceived)
            return (false, "Reward already claimed.");

        var rule = await ruleRepository.GetByIdAsync(progress.RuleId);
        if (rule == null)
            return (false, "Reward rule no longer exists.");

        var profile = await profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null)
            return (false, "Player profile not found.");

        // Atomic: two requests at the same moment must not both be paid
        var cycle = progress.CycleStart;
        var claimed = await progressRepository.FindOneAndUpdateAsync(
            p => p.Id == progressId && p.IsCompleted && !p.IsReceived && p.CycleStart == cycle,
            Builders<RewardProgress>.Update.Set(p => p.IsReceived, true).Set(p => p.ReceivedAt, DateTime.UtcNow));
        if (claimed == null)
            return (false, "Reward already claimed.");

        try
        {
            if (rule.Reward.Type == RewardType.Gems)
            {
                await profileRepository.FindOneAndUpdateAsync(p => p.PlayerId == playerId,
                    Builders<PlayerProfile>.Update.Inc(p => p.Gems, rule.Reward.Amount));
            }
            else
            {
                PlayerProfileService.ApplyReward(profile, rule.Reward);
                await profileService.UpdateAsync(profile.Id, profile);
            }
        }
        catch
        {
            // Not paid: let the player claim again
            await progressRepository.FindOneAndUpdateAsync(p => p.Id == progressId && p.CycleStart == cycle,
                Builders<RewardProgress>.Update.Set(p => p.IsReceived, false).Set(p => p.ReceivedAt, null));
            throw;
        }

        return (true, null);
    }
}
