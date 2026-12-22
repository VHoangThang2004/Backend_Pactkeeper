using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Text.Json.Serialization;

namespace GameInventoryApi.Models;

/// <summary>
/// Tracks a scheduled maintenance window, graceful match drain (up to 60 minutes),
/// player force-logout, atomic patch publish, optional global compensation, and server relaunch (Flow 5 Stages 5 & 6).
/// </summary>
[BsonIgnoreExtraElements]
public class MaintenanceCycle
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Lifecycle state: "SCHEDULED" | "DRAINING" | "MAINTENANCE_ACTIVE" | "COMPLETED" | "CANCELLED"
    /// </summary>
    public string Status { get; set; } = "SCHEDULED";

    public string Title { get; set; } = "Scheduled Patch Maintenance";
    public string NoticeMessage { get; set; } = string.Empty;

    /// <summary>
    /// UTC timestamp when login & matchmaking queue will automatically lock and drain starts.
    /// </summary>
    public DateTime ScheduledStartUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Optional UTC timestamp when maintenance is scheduled to end and the server will automatically reopen.
    /// </summary>
    public DateTime? ScheduledEndUtc { get; set; }

    /// <summary>
    /// Maximum wait duration (minutes) for active matches to conclude naturally before force-stopping and kicking sessions.
    /// Default = 60 minutes (Flow 5 Stage 5).
    /// </summary>
    public int MaxDrainMinutes { get; set; } = 60;

    public DateTime? DrainStartedAtUtc { get; set; }
    public DateTime? DrainDeadlineUtc { get; set; }
    public DateTime? PlayersKickedAtUtc { get; set; }
    public DateTime? Notification24hSentAtUtc { get; set; }
    public DateTime? Notification15mSentAtUtc { get; set; }

    public int KickedPlayerCount { get; set; }
    public int ForceStoppedMatchCount { get; set; }

    /// <summary>
    /// Optional linked BalancePatchDraft applied during this maintenance cycle.
    /// </summary>
    public string? LinkedDraftId { get; set; }

    public bool PatchPublished { get; set; }
    public bool UpdatedGameVersion { get; set; }
    public string PreviousVersion { get; set; } = string.Empty;
    public string TargetVersion { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string PatchNotes { get; set; } = string.Empty;
    public string? ArchivedSnapshotId { get; set; }
    public int AppliedDraftItemCount { get; set; }

    /// <summary>
    /// Optional global server-wide maintenance compensation (claimable Gems in mail, idempotent per cycle).
    /// </summary>
    public int CompensationGems { get; set; }
    [JsonIgnore]
    public int CompensationGold { get; set; }
    public bool CompensationSent { get; set; }
    public int CompensationRecipientCount { get; set; }

    /// <summary>
    /// Detailed chronological log of config/balance/version actions performed during this maintenance window.
    /// </summary>
    public List<MaintenanceActionRecord> PerformedActions { get; set; } = [];

    public string ScheduledBy { get; set; } = "Admin";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? PublishedBy { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public string? LaunchedBy { get; set; }
    public DateTime? LaunchedAtUtc { get; set; }
    public string? CancelledBy { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
}

[BsonIgnoreExtraElements]
public class MaintenanceActionRecord
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Category { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Actor { get; set; } = "Admin";
}
