namespace GameInventoryApi.DTOs;

public record RewardConditionDto(string Field, string Op, string Value);

public record CreateRewardRuleDto(
    string ActionType,
    List<RewardConditionDto> Conditions,
    string? AccumulateField,
    int TargetCount,
    RewardDto Reward,
    string? Title = null,
    string? Description = null
);

public record UpdateRewardRuleDto(
    string ActionType,
    List<RewardConditionDto> Conditions,
    string? AccumulateField,
    int TargetCount,
    RewardDto Reward,
    string? Title = null,
    string? Description = null
);

public record RewardRuleDto(
    string Id,
    string ActionType,
    List<RewardConditionDto> Conditions,
    string? AccumulateField,
    int TargetCount,
    RewardDto Reward,
    bool IsActive,
    string Title = "",
    string Description = ""
);

public record RewardRuleStatsDto(
    string RuleId,
    int TotalPlayers,
    int InProgressCount,
    int CompletedCount,
    int ReadyToClaimCount,
    int ClaimedCount
);

public record PlayerActionLogDto(
    string Id,
    string PlayerId,
    string ActionType,
    string ReferenceId,
    Dictionary<string, object> Facts,
    DateTime Timestamp
);
