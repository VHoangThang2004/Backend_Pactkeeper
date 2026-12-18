namespace GameInventoryApi.DTOs;

public class BalanceAnalyticsFilterDto
{
    public string? PatchVersion { get; set; }
    public string? Mode { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public bool SinceLastUpdate { get; set; } = false;
}

public class BalanceMetricItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty; // "Unit", "Weapon", "Trinket", "Skill"
    public int TotalMatches { get; set; }
    public int PickCount { get; set; }
    public double PickRate { get; set; }
    public int WinCount { get; set; }
    public double WinRate { get; set; }
    public int SurvivedCount { get; set; }
    public double SurvivalRate { get; set; }
    public double AvgDamage { get; set; }
    public bool IsOutlier { get; set; }
}

public class BalanceAnalyticsResponseDto
{
    public string? PatchVersion { get; set; }
    public List<string> AvailablePatchVersions { get; set; } = [];
    public string? Mode { get; set; }
    public int TotalMatches { get; set; }
    public string ActiveVersion { get; set; } = string.Empty;
    public DateTime? ActiveVersionUpdatedAt { get; set; }
    public DateTime? BalanceWindowStartUtc { get; set; }
    public string? BalanceBaselineNote { get; set; }
    public DateTime? AppliedFromDate { get; set; }
    public DateTime? AppliedToDate { get; set; }
    public string WindowScope { get; set; } = "ALL_TIME"; // SINCE_LAST_UPDATE | CUSTOM_RANGE | ALL_TIME
    public List<BalanceMetricItemDto> Units { get; set; } = [];
    public List<BalanceMetricItemDto> Weapons { get; set; } = [];
    public List<BalanceMetricItemDto> Trinkets { get; set; } = [];
    public List<BalanceMetricItemDto> Skills { get; set; } = [];
}

public class CreateBalanceSnapshotDto
{
    public string? PatchVersion { get; set; }
    public string? Label { get; set; }
    public string? Mode { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public bool SinceLastUpdate { get; set; } = true;
    public bool ResetBalanceBaseline { get; set; } = false;
    public string? TriggerType { get; set; }
    public string? PatchNotes { get; set; }
}

public class BalanceSnapshotSummaryDto
{
    public string Id { get; set; } = string.Empty;
    public string PatchVersion { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Mode { get; set; } = "ALL";
    public DateTime? WindowStartUtc { get; set; }
    public DateTime WindowEndUtc { get; set; }
    public string TriggerType { get; set; } = "MANUAL";
    public string? PatchNotes { get; set; }
    public int TotalMatches { get; set; }
    public int OutlierCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
}

public class BalanceSnapshotDetailDto : BalanceSnapshotSummaryDto
{
    public List<BalanceMetricItemDto> Units { get; set; } = [];
    public List<BalanceMetricItemDto> Weapons { get; set; } = [];
    public List<BalanceMetricItemDto> Trinkets { get; set; } = [];
    public List<BalanceMetricItemDto> Skills { get; set; } = [];
}

public class BalanceComparisonEndpointDto
{
    public string Source { get; set; } = "SNAPSHOT"; // SNAPSHOT | LIVE_CURRENT
    public string? SnapshotId { get; set; }
    public string PatchVersion { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public DateTime? WindowStartUtc { get; set; }
    public DateTime? WindowEndUtc { get; set; }
    public int TotalMatches { get; set; }
    public int OutlierCount { get; set; }
}

public class BalanceComparisonItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int BasePickCount { get; set; }
    public int TargetPickCount { get; set; }
    public double BasePickRate { get; set; }
    public double TargetPickRate { get; set; }
    public double PickRateDelta { get; set; }
    public double BaseWinRate { get; set; }
    public double TargetWinRate { get; set; }
    public double WinRateDelta { get; set; }
    public double BaseAvgDamage { get; set; }
    public double TargetAvgDamage { get; set; }
    public double AvgDamageDelta { get; set; }
    public bool BaseIsOutlier { get; set; }
    public bool TargetIsOutlier { get; set; }
    /// <summary>
    /// RESOLVED | PERSISTING | NEW_OUTLIER | BALANCED
    /// </summary>
    public string OutlierStatus { get; set; } = "BALANCED";
}

public class BalanceComparisonSummaryDto
{
    public int OutliersResolved { get; set; }
    public int OutliersPersisting { get; set; }
    public int NewOutliers { get; set; }
    public int MatchVolumeDelta { get; set; }
}

public class BalanceComparisonResponseDto
{
    public BalanceComparisonEndpointDto Base { get; set; } = new();
    public BalanceComparisonEndpointDto Target { get; set; } = new();
    public BalanceComparisonSummaryDto Summary { get; set; } = new();
    public List<BalanceComparisonItemDto> Units { get; set; } = [];
    public List<BalanceComparisonItemDto> Weapons { get; set; } = [];
    public List<BalanceComparisonItemDto> Trinkets { get; set; } = [];
    public List<BalanceComparisonItemDto> Skills { get; set; } = [];
}
