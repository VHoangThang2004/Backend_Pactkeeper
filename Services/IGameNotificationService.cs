using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IGameNotificationService
{
    Task<List<GameNotification>> GetPlayerGameNotificationsAsync(string playerId);
    Task<bool> MarkAsReadAsync(string playerId, string notificationId);
    Task<bool> MarkAllAsReadAsync(string playerId);
    Task<GameNotification> CreateGameNotificationAsync(
        string? playerId,
        string type,
        string title,
        string message,
        DateTime? expiresAt = null,
        int rewardGems = 0,
        string? maintenanceCycleId = null);
    Task<GameNotification> UpsertMaintenanceNotificationAsync(
        string playerId,
        string maintenanceCycleId,
        string type,
        string title,
        string message,
        DateTime? expiresAt = null,
        int rewardGems = 0);
    Task<ClaimMaintenanceRewardResult> ClaimMaintenanceRewardAsync(string playerId, string notificationId);
}

public sealed record ClaimMaintenanceRewardResult(
    bool Success,
    bool AlreadyClaimed,
    string Message,
    int RewardGems = 0,
    int GemsBalance = 0);
