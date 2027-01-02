using GameInventoryApi.Models;

namespace GameInventoryApi.DTOs;

public class GameVersionDto
{
    public string LatestVersion { get; set; } = "0.912";
    public string MinSupportedVersion { get; set; } = "0.901";
    public string DownloadUrl { get; set; } = string.Empty;
    public string PatchNotes { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime BalanceWindowStartUtc { get; set; } = DateTime.UtcNow;
    public string? BalanceBaselineNote { get; set; }
    public string? ArchivedSnapshotId { get; set; }
    public string? ArchivedPatchVersion { get; set; }
    public List<GameVersionReleaseEntry> ReleaseHistory { get; set; } = [];
}

public class UpdateGameVersionDto
{
    public string LatestVersion { get; set; } = string.Empty;
    public string MinSupportedVersion { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string? PatchNotes { get; set; }
    public bool SnapshotPreviousVersion { get; set; } = true;
}

public class VersionCheckResultDto
{
    public bool Allowed { get; set; }
    public bool ForceUpdate { get; set; }
    public bool UpdateAvailable { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ClientVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string MinSupportedVersion { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string PatchNotes { get; set; } = string.Empty;
    public DateTime CheckedAtUtc { get; set; } = DateTime.UtcNow;
}
