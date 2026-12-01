using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

[BsonIgnoreExtraElements] // shared DB: backends on older code must still read docs with newer fields
public class SystemConfig
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ConfigKey { get; set; } = "global";
    public bool MaintenanceMode { get; set; } = false;
    public string MaintenanceTitle { get; set; } = "Scheduled Realm Maintenance";
    public string MaintenanceMessage { get; set; } = "Pactkeeper servers are undergoing maintenance. Please check back shortly.";
    public DateTime? MaintenanceEstimatedEndUtc { get; set; }
    public int MatchmakingMaxQueueSeconds { get; set; } = 120;
    public int MaxConcurrentMatches { get; set; } = 24;
    public bool EnableRankedQueue { get; set; } = true;
    public bool EnableFriendlyMatches { get; set; } = true;
    public bool EnableGachaSummons { get; set; } = true;
    public bool EnableTopUpStore { get; set; } = true;
    // Admin overrides, port ("9000") → locked. Ports without an entry fall back to ServerConfig.GamePorts (listed = unlocked).
    // Per-port entries, not a full list: local dev backends share this DB with other port ranges and must not overwrite the VPS's.
    public Dictionary<string, bool>? GamePortLocks { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string UpdatedBy { get; set; } = "System";
}
