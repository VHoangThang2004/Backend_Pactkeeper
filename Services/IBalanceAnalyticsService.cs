using GameInventoryApi.DTOs;
using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IBalanceAnalyticsService
{
    Task<BalanceAnalyticsResponseDto> GetBalanceMetricsAsync(BalanceAnalyticsFilterDto filter);
    Task<MatchUnitTelemetry> RecordTelemetryAsync(MatchUnitTelemetry telemetry);

    Task<BalanceSnapshotDetailDto> CreateSnapshotAsync(CreateBalanceSnapshotDto dto, string? adminUsername);
    Task<List<BalanceSnapshotSummaryDto>> BackfillOfficialVersionSnapshotsAsync(string? adminUsername);
    Task<List<BalanceSnapshotSummaryDto>> GetSnapshotsAsync(string? patchVersion = null);
    Task<BalanceSnapshotDetailDto?> GetSnapshotByIdAsync(string id);
    Task<bool> DeleteSnapshotAsync(string id, string? adminUsername);
    Task<BalanceComparisonResponseDto?> CompareAsync(
        string baseSnapshotId,
        string? targetSnapshotId,
        bool targetLive = false,
        string? mode = null);
}
