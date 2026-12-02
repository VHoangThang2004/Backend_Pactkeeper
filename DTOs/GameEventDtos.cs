namespace GameInventoryApi.DTOs;

public record LoginDaySlotDto(
    int Day,
    int RewardGems,
    bool IsUnlocked,
    bool IsClaimed
);

public record AscensionRewardSlotDto(
    int RequiredLevel,
    int RewardGems,
    bool IsUnlocked,
    bool IsClaimed
);

public record EventItemStateDto(
    string EventKey,
    string Title,
    string EventType,
    bool IsEnabled,
    bool IsTimeExpired,
    bool IsCompleted,
    bool IsVisible,
    long RemainingSeconds,
    DateTime? StartAtUtc,
    DateTime? EndAtUtc,
    int CycleNumber,
    int UnlockedLoginDays,
    List<LoginDaySlotDto> LoginDays,
    bool X2FirstTopUpUsed,
    List<string> X2UsedPackIds,
    List<AscensionRewardSlotDto> AscensionItems,
    int VisitRewardGems,
    bool WebsiteVisited,
    bool WebsiteRewardClaimed
);

public record PlayerEventsOverviewDto(
    DateTime ServerTimeUtc,
    string TodayDateKey,
    int PlayerLevel,
    int PlayerGems,
    List<EventItemStateDto> Events
);

public record EventActionResultDto(
    bool Success,
    string Message,
    int RewardGemsGranted,
    PlayerEventsOverviewDto Overview
);

public record ActivateEventRequestDto(
    int? DurationDays = null,
    bool ResetCycle = true
);

public record AdminEventConfigDto(
    string EventKey,
    string Title,
    string EventType,
    bool IsEnabled,
    bool IsActiveNow,
    int DefaultDurationDays,
    long RemainingSeconds,
    DateTime? StartAtUtc,
    DateTime? EndAtUtc,
    int CycleNumber,
    DateTime UpdatedAt
);
