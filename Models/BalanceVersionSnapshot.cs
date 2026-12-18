using GameInventoryApi.DTOs;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

[BsonIgnoreExtraElements]
public class BalanceVersionSnapshot
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string PatchVersion { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Mode { get; set; } = "ALL";

    public DateTime? WindowStartUtc { get; set; }
    public DateTime WindowEndUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// AUTO_ON_VERSION_PUBLISH | MANUAL | HOTFIX_BASELINE
    /// </summary>
    public string TriggerType { get; set; } = "MANUAL";

    public string? PatchNotes { get; set; }

    public int TotalMatches { get; set; }
    public int OutlierCount { get; set; }

    public List<BalanceMetricItemDto> Units { get; set; } = [];
    public List<BalanceMetricItemDto> Weapons { get; set; } = [];
    public List<BalanceMetricItemDto> Trinkets { get; set; } = [];
    public List<BalanceMetricItemDto> Skills { get; set; } = [];

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = "System";
}
