using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

public class SystemConfigService : ISystemConfigService
{
    private const string GlobalKey = "global";
    private readonly IMongoCollection<SystemConfig> _collection;
    private readonly IMongoRepository<AdminAuditLog> _auditRepository;
    private readonly ServerState _serverState;

    public SystemConfigService(
        IMongoDatabase database,
        IMongoRepository<AdminAuditLog> auditRepository,
        ServerState serverState)
    {
        _collection = database.GetCollection<SystemConfig>("SystemConfigs");
        _auditRepository = auditRepository;
        _serverState = serverState;
    }

    public async Task<SystemConfig> GetConfigAsync()
    {
        var existing = await _collection.Find(c => c.ConfigKey == GlobalKey).FirstOrDefaultAsync();
        if (existing != null) return existing;

        var initial = new SystemConfig
        {
            ConfigKey = GlobalKey,
            MaintenanceMode = _serverState.LoginBlocked,
            UpdatedAt = DateTime.UtcNow,
            UpdatedBy = "System"
        };
        await _collection.InsertOneAsync(initial);
        return initial;
    }

    public async Task<SystemConfig> UpdateConfigAsync(
        UpdateSystemConfigRequestDto dto,
        string actorUsername,
        string actorRole)
    {
        var current = await GetConfigAsync();
        var before = new
        {
            current.MaintenanceMode,
            current.MaintenanceTitle,
            current.MatchmakingMaxQueueSeconds,
            current.MaxConcurrentMatches,
            current.EnableRankedQueue,
            current.EnableFriendlyMatches,
            current.EnableGachaSummons,
            current.EnableTopUpStore
        };

        current.MaintenanceMode = dto.MaintenanceMode;
        current.MaintenanceTitle = string.IsNullOrWhiteSpace(dto.MaintenanceTitle)
            ? "Scheduled Realm Maintenance"
            : dto.MaintenanceTitle.Trim()[..Math.Min(dto.MaintenanceTitle.Trim().Length, 120)];
        current.MaintenanceMessage = string.IsNullOrWhiteSpace(dto.MaintenanceMessage)
            ? "Pactkeeper servers are undergoing maintenance. Please check back shortly."
            : dto.MaintenanceMessage.Trim()[..Math.Min(dto.MaintenanceMessage.Trim().Length, 500)];
        current.MaintenanceEstimatedEndUtc = dto.MaintenanceEstimatedEndUtc;
        current.MatchmakingMaxQueueSeconds = Math.Clamp(dto.MatchmakingMaxQueueSeconds, 15, 1800);
        current.MaxConcurrentMatches = Math.Clamp(dto.MaxConcurrentMatches, 1, 200);
        current.EnableRankedQueue = dto.EnableRankedQueue;
        current.EnableFriendlyMatches = dto.EnableFriendlyMatches;
        current.EnableGachaSummons = dto.EnableGachaSummons;
        current.EnableTopUpStore = dto.EnableTopUpStore;
        current.UpdatedAt = DateTime.UtcNow;
        current.UpdatedBy = actorUsername;

        await _collection.ReplaceOneAsync(c => c.Id == current.Id, current);

        // Keep runtime ServerState aligned when toggling global maintenance mode
        if (current.MaintenanceMode && !_serverState.LoginBlocked)
        {
            _serverState.LoginBlocked = true;
            _serverState.MatchmakingBlocked = true;
        }
        else if (!current.MaintenanceMode && before.MaintenanceMode)
        {
            _serverState.LoginBlocked = false;
            _serverState.MatchmakingBlocked = false;
        }

        await AdminSecurityHelper.TryRecordAuditAsync(_auditRepository, new AdminAuditLog
        {
            Timestamp = DateTime.UtcNow,
            ActorUsername = actorUsername,
            ActorRole = actorRole,
            Action = "SYSTEM_CONFIG_UPDATED",
            Category = "SERVER",
            Severity = "HIGH",
            TargetType = "SystemConfig",
            TargetId = current.Id,
            TargetLabel = "Global Realm Configuration",
            Rationale = dto.Rationale?.Trim(),
            BeforeStateJson = AdminSecurityHelper.SerializeObjectState(before),
            AfterStateJson = AdminSecurityHelper.SerializeObjectState(new
            {
                current.MaintenanceMode,
                current.MaintenanceTitle,
                current.MatchmakingMaxQueueSeconds,
                current.MaxConcurrentMatches,
                current.EnableRankedQueue,
                current.EnableFriendlyMatches,
                current.EnableGachaSummons,
                current.EnableTopUpStore
            }),
            Status = "SUCCESS"
        });

        return current;
    }
}
