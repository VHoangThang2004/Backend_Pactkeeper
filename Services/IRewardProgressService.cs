using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IRewardProgressService
{
    Task<List<RewardProgress>> GetAllAsync();
    Task<List<RewardProgress>> GetByPlayerIdAsync(string playerId);
    /// <summary>Starts over daily / weekly quests of an older cycle; unclaimed gems go to the mailbox.</summary>
    Task RollOverAsync(string playerId);
    Task<(bool Success, string? Error)> ClaimAsync(string playerId, string progressId);
}
