using GameInventoryApi.Models;

namespace GameInventoryApi.DTOs;

public class UpsertBalanceDraftItemDto
{
    public string EntityType { get; set; } = "UNIT";
    public int EntityId { get; set; }
    public int? Grade { get; set; }
    public BalanceStatSnapshot ProposedStats { get; set; } = new();
    public string? TargetVersion { get; set; }
    public string? Summary { get; set; }
    public string Rationale { get; set; } = string.Empty;
}

public class ScheduleMaintenanceDto
{
    public string Title { get; set; } = "Scheduled Patch Maintenance";
    public string NoticeMessage { get; set; } = string.Empty;
    public DateTime ScheduledStartUtc { get; set; } = DateTime.UtcNow.AddMinutes(15);
    public int MaxDrainMinutes { get; set; } = 60;
    public bool BroadcastAdvanceNotice { get; set; } = true;
    public string? LinkedDraftId { get; set; }
    public string? TargetVersion { get; set; }
}

public class PublishMaintenancePatchDto
{
    public string TargetVersion { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string PatchNotes { get; set; } = string.Empty;
    public string? AnnouncementTitle { get; set; }
    public bool ApplyActiveDraft { get; set; } = true;
    public int CompensationGems { get; set; } = 0;
    public int CompensationGold { get; set; } = 0;
}

public class MaintenanceStatusResponseDto
{
    public MaintenanceCycle? ActiveCycle { get; set; }
    public List<MaintenanceCycle> RecentCycles { get; set; } = [];
    public bool LoginBlocked { get; set; }
    public bool MatchmakingBlocked { get; set; }
    public bool MaintenanceMode { get; set; }
    public int ActiveMatchesCount { get; set; }
    public int? RemainingDrainSeconds { get; set; }
    public BalancePatchDraft? ActiveDraft { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string MinSupportedVersion { get; set; } = string.Empty;
}

public class PublishMaintenancePatchResultDto
{
    public MaintenanceCycle Cycle { get; set; } = new();
    public GameVersionDto GameVersion { get; set; } = new();
    public BalanceSnapshotDetailDto? ArchivedSnapshot { get; set; }
    public int AppliedDraftItems { get; set; }
    public int CompensationRecipients { get; set; }
}
