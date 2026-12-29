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
    /// <summary>Deletes one mail for this player; returns why not, or null when done.</summary>
    Task<string?> DeleteAsync(string playerId, string notificationId);
    /// <summary>Deletes every read mail without an unclaimed reward; returns how many.</summary>
    Task<int> DeleteReadAsync(string playerId);
    Task<ClaimMaintenanceRewardResult> ClaimMaintenanceRewardAsync(string playerId, string notificationId);
}

public sealed record ClaimMaintenanceRewardResult(
    bool Success,
    bool AlreadyClaimed,
    string Message,
    int RewardGems = 0,
    int GemsBalance = 0);
