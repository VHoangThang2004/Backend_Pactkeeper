using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public record UpdateSystemConfigRequestDto(
    bool MaintenanceMode,
    string? MaintenanceTitle,
    string? MaintenanceMessage,
    DateTime? MaintenanceEstimatedEndUtc,
    int MatchmakingMaxQueueSeconds,
    int MaxConcurrentMatches,
    bool EnableRankedQueue,
    bool EnableFriendlyMatches,
    bool EnableGachaSummons,
    bool EnableTopUpStore,
    string? Rationale = null
);

public record PublicSystemConfigDto(
    bool MaintenanceMode,
    string MaintenanceTitle,
    string MaintenanceMessage,
    DateTime? MaintenanceEstimatedEndUtc,
    bool EnableRankedQueue,
    bool EnableFriendlyMatches,
    bool EnableGachaSummons,
    bool EnableTopUpStore,
    DateTime UpdatedAt,
    string? ScheduledCycleId = null,
    string? ScheduledMaintenanceTitle = null,
    string? ScheduledMaintenanceMessage = null,
    DateTime? ScheduledMaintenanceStartUtc = null,
    DateTime? ScheduledMaintenanceEndUtc = null
);

public interface ISystemConfigService
{
    Task<SystemConfig> GetConfigAsync();
    Task<SystemConfig> UpdateConfigAsync(UpdateSystemConfigRequestDto dto, string actorUsername, string actorRole);
    IReadOnlyCollection<int> GetUnlockedGamePorts(SystemConfig config);
    Task<SystemConfig> SetGamePortLockedAsync(int port, bool locked, string? rationale, string actorUsername, string actorRole);
}
