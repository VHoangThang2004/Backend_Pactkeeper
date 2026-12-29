using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

/// <summary>
/// Daily / weekly quests start over at 00:00 UTC (weekly: Monday), the same moments as the shop limits.
/// One progress record per player and quest is reused forever; nothing runs at reset time, an old record is
/// started over the next time the player's quests or mails are touched.
/// </summary>
public static class QuestCycle
{
    public const int MailDays = 7;
    public const string MailType = "reward";

    public static DateTime Start(PurchaseLimitReset period, DateTime now) => period == PurchaseLimitReset.Weekly
        ? now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7))
        : now.Date;

    public static DateTime End(PurchaseLimitReset period, DateTime start) =>
        start.AddDays(period == PurchaseLimitReset.Weekly ? 7 : 1);

    public static int SecondsUntilReset(PurchaseLimitReset period, DateTime now) => period == PurchaseLimitReset.Lifetime
        ? 0
        : (int)Math.Ceiling((End(period, Start(period, now)) - now).TotalSeconds);

    /// <summary>Starts over every record of an older day / week. Finished but unclaimed gems go to the mailbox.</summary>
    public static async Task RollOverAsync(
        string playerId,
        IMongoRepository<RewardRule> ruleRepository,
        IMongoRepository<RewardProgress> progressRepository,
        IGameNotificationService mails)
    {
        // Inactive rules too: a quest switched off today still owes yesterday's reward
        // "== Daily or Weekly", never "!= Lifetime": MongoDB would also return every rule saved before this field existed
        var rules = (await ruleRepository.GetAllByFilterAsync(r =>
                r.ResetPeriod == PurchaseLimitReset.Daily || r.ResetPeriod == PurchaseLimitReset.Weekly))
            .ToDictionary(r => r.Id);
        if (rules.Count == 0) return;

        var now = DateTime.UtcNow;
        var unclaimed = new List<(PurchaseLimitReset Period, DateTime ExpiresAt, int Gems)>();

        foreach (var progress in await progressRepository.GetAllByFilterAsync(p => p.PlayerId == playerId))
        {
            if (!rules.TryGetValue(progress.RuleId, out var rule)) continue;

            string id = progress.Id;
            var oldStart = progress.CycleStart;
            var newStart = Start(rule.ResetPeriod, now);
            if (oldStart >= newStart) continue;

            // Atomic: only one request can start this record over, so the reward is mailed once
            var before = await progressRepository.FindOneAndUpdateAsync(
                p => p.Id == id && p.CycleStart == oldStart,
                Builders<RewardProgress>.Update
                    .Set(p => p.CycleStart, newStart)
                    .Set(p => p.CurrentCount, 0)
                    .Set(p => p.IsCompleted, false)
                    .Set(p => p.CompletedAt, null)
                    .Set(p => p.IsReceived, false)
                    .Set(p => p.ReceivedAt, null));

            if (before is not { IsCompleted: true, IsReceived: false } || rule.Reward.Type != RewardType.Gems) continue;

            var resetAt = oldStart.HasValue ? End(rule.ResetPeriod, oldStart.Value) : newStart;
            unclaimed.Add((rule.ResetPeriod, resetAt.AddDays(MailDays), rule.Reward.Amount));
        }

        foreach (var mail in unclaimed.Where(u => u.ExpiresAt > now).GroupBy(u => (u.Period, u.ExpiresAt)))
        {
            int gems = mail.Sum(u => u.Gems);
            string kind = mail.Key.Period == PurchaseLimitReset.Weekly ? "weekly" : "daily";
            try
            {
                await mails.CreateGameNotificationAsync(playerId, MailType, "Unclaimed quest rewards",
                    $"You finished {(mail.Count() == 1 ? $"a {kind} quest" : $"{mail.Count()} {kind} quests")} but did not claim the reward. " +
                    $"Here it is: {gems:N0} gems. Claim it before {mail.Key.ExpiresAt:d MMMM yyyy}.",
                    mail.Key.ExpiresAt, gems);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Quest] LOST REWARD: could not mail {gems} gems to {playerId}: {ex.Message}");
            }
        }
    }
}
