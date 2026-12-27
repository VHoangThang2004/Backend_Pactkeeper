namespace GameInventoryApi.DTOs;

public record MatchSessionDto(
    string MatchId,
    string Player1Id,
    string Player2Id,
    string ServerIp,
    int ServerPort,
    string Status,
    string Mode,
    DateTime? CreatedAt = null,
    DateTime? CompletedAt = null,
    string? WinnerPlayerId = null,
    bool? HasLogFile = null
);

public record VerifyPlayerRequestDto(string Token);
public record HeartbeatDto(string? Phase);
public record VerifyPlayerResponseDto(string PlayerId);

public record MatchSessionJoinInfoDto(
    string MatchId,
    string ServerIp,
    int ServerPort,
    string Mode,
    string Player1Name,
    string Player2Name
);

public record StartMatchRequestDto(
    string Player1Id,
    string Player2Id
);
public record MatchInfoDto(
    string MatchId,
    string Mode,
    string MapId
);

public record AfterMatchPlayerDataDto(
    string PlayerId,
    int UnitsAlive,
    int TotalUnits,
    int UnitsDefeated = 0,
    List<GameInventoryApi.Models.LoadoutUnitData>? Loadout = null,
    int DamageDealt = 0,
    int DamageTaken = 0,
    int HealingDone = 0,
    int Timeouts = 0,
    List<GameInventoryApi.Models.UnitStatsData>? Units = null
);

public record MatchResultDataDto(
    string WinnerId,
    int DurationSeconds,
    int TotalInstants,
    List<AfterMatchPlayerDataDto> AfterMatchTeamData,
    bool IsForfeit = false,
    string? ForfeitPlayerId = null,
    int Player1RatingDelta = 0,
    int Player2RatingDelta = 0,
    bool HasRatingDelta = false,
    int Player1ExpGained = 0,
    int Player2ExpGained = 0,
    bool HasExpReward = false,
    int Player1GemsGained = 0,
    int Player2GemsGained = 0
);

public record MatchHistoryDto(
    string MatchId,
    string Player1Id,
    string Player2Id,
    string Status,
    MatchResultDataDto? Result,
    DateTime CompletedAt,
    string Mode = "pvp",
    string Player1Name = "",
    string Player2Name = ""
);

public record PlayerMatchHistoryItemDto(
    string MatchId,
    string Mode,
    string OpponentId,
    string OpponentName,
    bool IsWinner,
    bool IsDraw,
    bool IsForfeit,
    int ScoreDelta,
    bool HasScoreDelta,
    DateTime CompletedAt
);

public record MatchLogResponseDto(
    string MatchId,
    string Logs,
    string? LogPath = null,
    int TotalLines = 0,
    string? Status = null,
    DateTime? RetrievedAt = null
);

public record ForceStopMatchRequestDto(string? Reason = null);

public record MatchLogFileInfo(
    string MatchId,
    string FileName,
    long FileSizeBytes,
    DateTime LastModifiedUtc,
    DateTime CreatedAtUtc,
    string? Mode = null,
    string? Status = null,
    string? Player1Id = null,
    string? Player2Id = null,
    string? Player1Name = null,
    string? Player2Name = null,
    string? ServerIp = null,
    int? ServerPort = null
);


