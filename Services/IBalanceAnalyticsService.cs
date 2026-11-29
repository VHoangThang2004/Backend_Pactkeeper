using GameInventoryApi.DTOs;
using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IBalanceAnalyticsService
{
    Task<BalanceAnalyticsResponseDto> GetBalanceMetricsAsync(BalanceAnalyticsFilterDto filter);
    Task<MatchUnitTelemetry> RecordTelemetryAsync(MatchUnitTelemetry telemetry);
}
