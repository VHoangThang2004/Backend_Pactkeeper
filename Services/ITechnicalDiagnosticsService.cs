using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public record TechnicalDiagnosticsSummaryDto(
    int HoursWindow,
    long TotalEvents,
    long LoginErrorsCount,
    long MatchmakingErrorsCount,
    long PaymentErrorsCount,
    long SystemErrorsCount,
    long CriticalCount,
    ApiTelemetrySnapshotDto Api
);

public interface ITechnicalDiagnosticsService
{
    Task LogAsync(
        string category,
        string severity,
        string source,
        string message,
        string? playerId = null,
        string? username = null,
        string? matchId = null,
        long? orderCode = null,
        string? requestPath = null,
        int? statusCode = null,
        string? ipAddress = null,
        string? details = null);

    Task<List<TechnicalDiagnosticEvent>> GetEventsAsync(
        string? category = null,
        string? severity = null,
        string? search = null,
        int limit = 100);

    Task<TechnicalDiagnosticsSummaryDto> GetSummaryAsync(int hours = 24);
}
