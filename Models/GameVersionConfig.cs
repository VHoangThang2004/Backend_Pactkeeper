using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

[BsonIgnoreExtraElements]
public class GameVersionReleaseEntry
{
    public string Version { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FileSizeLabel { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public DateTime ReleasedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAtUtc { get; set; }
    public string PatchNotes { get; set; } = string.Empty;
}

[BsonIgnoreExtraElements]
public class GameVersionConfig
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string LatestVersion { get; set; } = "0.912";
    public string MinSupportedVersion { get; set; } = "0.901";
    public string DownloadUrl { get; set; } = string.Empty;
    public string PatchNotes { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? BalanceWindowStartUtc { get; set; }
    public string? BalanceBaselineNote { get; set; }
    public string? UpdatedBy { get; set; }
    public List<GameVersionReleaseEntry> ReleaseHistory { get; set; } = [];
}
