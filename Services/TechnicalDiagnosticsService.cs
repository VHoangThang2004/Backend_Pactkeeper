using GameInventoryApi.Models;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

public class TechnicalDiagnosticsService : ITechnicalDiagnosticsService
{
    private const int MaxStoredFetch = 500;
    private readonly IMongoCollection<TechnicalDiagnosticEvent> _collection;
    private readonly ApiTelemetryTracker _telemetryTracker;

    public TechnicalDiagnosticsService(
        IMongoDatabase database,
        ApiTelemetryTracker telemetryTracker)
    {
        _collection = database.GetCollection<TechnicalDiagnosticEvent>("TechnicalDiagnosticLogs");
        _telemetryTracker = telemetryTracker;
    }

    public async Task LogAsync(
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
        string? details = null)
    {
        try
        {
            var evt = new TechnicalDiagnosticEvent
            {
                TimestampUtc = DateTime.UtcNow,
                Category = NormalizeCategory(category),
                Severity = NormalizeSeverity(severity),
                Source = Truncate(source, 80) ?? "Backend",
                Message = Truncate(message, 500) ?? "Diagnostic event recorded.",
                PlayerId = Truncate(playerId, 64),
                Username = Truncate(username, 80),
                MatchId = Truncate(matchId, 80),
                OrderCode = orderCode,
                RequestPath = Truncate(requestPath, 200),
                StatusCode = statusCode,
                IpAddress = Truncate(ipAddress, 64),
                Details = Truncate(details, 1500)
            };
            await _collection.InsertOneAsync(evt);
        }
        catch (Exception ex)
        {
            // Never allow diagnostics logging to disrupt core API / game traffic
            Console.WriteLine($"[Diagnostics] Failed to persist event ({category}/{source}): {ex.Message}");
        }
    }

    public async Task<List<TechnicalDiagnosticEvent>> GetEventsAsync(
        string? category = null,
        string? severity = null,
        string? search = null,
        int limit = 100)
    {
        var filterBuilder = Builders<TechnicalDiagnosticEvent>.Filter;
        var filters = new List<FilterDefinition<TechnicalDiagnosticEvent>>();

        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            filters.Add(filterBuilder.Eq(e => e.Category, NormalizeCategory(category)));
        }

        if (!string.IsNullOrWhiteSpace(severity) && !string.Equals(severity, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            filters.Add(filterBuilder.Eq(e => e.Severity, NormalizeSeverity(severity)));
        }

        var combinedFilter = filters.Count > 0 ? filterBuilder.And(filters) : filterBuilder.Empty;
        var effectiveLimit = limit <= 0 ? MaxStoredFetch : Math.Clamp(limit, 1, MaxStoredFetch);

        var items = await _collection
            .Find(combinedFilter)
            .SortByDescending(e => e.TimestampUtc)
            .Limit(string.IsNullOrWhiteSpace(search) ? effectiveLimit : MaxStoredFetch)
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim();
            items = items
                .Where(e =>
                    (e.Message?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.Source?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.PlayerId?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.Username?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.MatchId?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.RequestPath?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.Details?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.OrderCode?.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
                .Take(effectiveLimit)
                .ToList();
        }

        return items;
    }

    public async Task<TechnicalDiagnosticsSummaryDto> GetSummaryAsync(int hours = 24)
    {
        var clampedHours = Math.Clamp(hours, 1, 168);
        var sinceUtc = DateTime.UtcNow.AddHours(-clampedHours);
        var recent = await _collection
            .Find(e => e.TimestampUtc >= sinceUtc)
            .ToListAsync();

        return new TechnicalDiagnosticsSummaryDto(
            HoursWindow: clampedHours,
            TotalEvents: recent.Count,
            LoginErrorsCount: recent.Count(e => e.Category == "LOGIN_ERROR"),
            MatchmakingErrorsCount: recent.Count(e => e.Category == "MATCHMAKING_ERROR"),
            PaymentErrorsCount: recent.Count(e => e.Category == "PAYMENT_ERROR"),
            SystemErrorsCount: recent.Count(e => e.Category == "SYSTEM_ERROR"),
            CriticalCount: recent.Count(e => e.Severity == "CRITICAL"),
            Api: _telemetryTracker.GetSnapshot(12)
        );
    }

    private static string NormalizeCategory(string? raw) => (raw ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "LOGIN_ERROR" => "LOGIN_ERROR",
        "MATCHMAKING_ERROR" => "MATCHMAKING_ERROR",
        "PAYMENT_ERROR" => "PAYMENT_ERROR",
        _ => "SYSTEM_ERROR"
    };

    private static string NormalizeSeverity(string? raw) => (raw ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "CRITICAL" => "CRITICAL",
        "WARN" or "WARNING" => "WARN",
        _ => "ERROR"
    };

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
    }
}
