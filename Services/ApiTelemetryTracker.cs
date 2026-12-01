using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace GameInventoryApi.Services;

public record ApiRouteMetricDto(
    string Route,
    long TotalRequests,
    long Error4xxCount,
    long Error5xxCount,
    double ErrorRatePercent,
    double AvgLatencyMs,
    double MaxLatencyMs
);

public record ApiTelemetrySnapshotDto(
    double UptimeSeconds,
    long TotalRequests,
    long Status2xxCount,
    long Status4xxCount,
    long Status5xxCount,
    double ErrorRatePercent,
    double ServerErrorRatePercent,
    double AvgLatencyMs,
    double P95LatencyMs,
    int RecentWindowCount,
    int ErrorsLast5Min,
    List<ApiRouteMetricDto> TopRoutes
);

/// <summary>
/// Thread-safe, lightweight in-memory HTTP telemetry tracker for API latency and 4xx/5xx error rates.
/// Zero database overhead on individual requests.
/// </summary>
public class ApiTelemetryTracker
{
    private const int MaxRecentSamples = 1000;
    private readonly DateTime _startedAtUtc = DateTime.UtcNow;
    private readonly object _ringLock = new();
    private readonly Queue<(DateTime TimestampUtc, int StatusCode, double LatencyMs)> _recentSamples = new(MaxRecentSamples);
    private readonly ConcurrentDictionary<string, RouteBucket> _routes = new(StringComparer.OrdinalIgnoreCase);

    private long _totalRequests;
    private long _status2xx;
    private long _status4xx;
    private long _status5xx;

    private static readonly Regex GuidRegex = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled);

    private static readonly Regex ObjectIdRegex = new(
        @"(?<=/)[0-9a-fA-F]{24}(?=/|$)",
        RegexOptions.Compiled);

    private static readonly Regex NumericSegmentRegex = new(
        @"(?<=/)\d+(?=/|$)",
        RegexOptions.Compiled);

    private sealed class RouteBucket
    {
        public long Total;
        public long Err4xx;
        public long Err5xx;
        public double TotalLatencyMs;
        public double MaxLatencyMs;
        public readonly object Lock = new();
    }

    public static bool ShouldIgnorePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        return path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/admin/server-health", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/admin/diagnostics", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeRoute(string method, string? rawPath)
    {
        var path = string.IsNullOrWhiteSpace(rawPath) ? "/" : rawPath.Trim();
        path = GuidRegex.Replace(path, "{id}");
        path = ObjectIdRegex.Replace(path, "{id}");
        path = NumericSegmentRegex.Replace(path, "{num}");
        return $"{method.ToUpperInvariant()} {path}";
    }

    public void Record(string method, string? rawPath, int statusCode, double latencyMs)
    {
        if (ShouldIgnorePath(rawPath)) return;

        var clampedLatency = Math.Max(0, latencyMs);
        Interlocked.Increment(ref _totalRequests);
        if (statusCode >= 500) Interlocked.Increment(ref _status5xx);
        else if (statusCode >= 400) Interlocked.Increment(ref _status4xx);
        else if (statusCode >= 200 && statusCode < 400) Interlocked.Increment(ref _status2xx);

        var now = DateTime.UtcNow;
        lock (_ringLock)
        {
            if (_recentSamples.Count >= MaxRecentSamples)
                _recentSamples.Dequeue();
            _recentSamples.Enqueue((now, statusCode, clampedLatency));
        }

        var routeKey = NormalizeRoute(method, rawPath);
        var bucket = _routes.GetOrAdd(routeKey, _ => new RouteBucket());
        lock (bucket.Lock)
        {
            bucket.Total++;
            if (statusCode >= 500) bucket.Err5xx++;
            else if (statusCode >= 400) bucket.Err4xx++;
            bucket.TotalLatencyMs += clampedLatency;
            if (clampedLatency > bucket.MaxLatencyMs) bucket.MaxLatencyMs = clampedLatency;
        }
    }

    public ApiTelemetrySnapshotDto GetSnapshot(int topRouteCount = 12)
    {
        var total = Interlocked.Read(ref _totalRequests);
        var s2xx = Interlocked.Read(ref _status2xx);
        var s4xx = Interlocked.Read(ref _status4xx);
        var s5xx = Interlocked.Read(ref _status5xx);

        List<(DateTime TimestampUtc, int StatusCode, double LatencyMs)> samples;
        lock (_ringLock)
        {
            samples = [.. _recentSamples];
        }

        double avgLatency = 0;
        double p95Latency = 0;
        int errorsLast5Min = 0;
        var cutoff5m = DateTime.UtcNow.AddMinutes(-5);

        if (samples.Count > 0)
        {
            var sortedLatencies = samples.Select(s => s.LatencyMs).OrderBy(x => x).ToArray();
            avgLatency = Math.Round(sortedLatencies.Average(), 1);
            var p95Index = (int)Math.Ceiling(sortedLatencies.Length * 0.95) - 1;
            p95Index = Math.Clamp(p95Index, 0, sortedLatencies.Length - 1);
            p95Latency = Math.Round(sortedLatencies[p95Index], 1);
            errorsLast5Min = samples.Count(s => s.TimestampUtc >= cutoff5m && s.StatusCode >= 400);
        }

        var errorRate = total > 0 ? Math.Round((double)(s4xx + s5xx) / total * 100.0, 2) : 0.0;
        var serverErrorRate = total > 0 ? Math.Round((double)s5xx / total * 100.0, 2) : 0.0;

        var topRoutes = _routes
            .Select(kvp =>
            {
                lock (kvp.Value.Lock)
                {
                    var t = kvp.Value.Total;
                    var errs = kvp.Value.Err4xx + kvp.Value.Err5xx;
                    return new ApiRouteMetricDto(
                        Route: kvp.Key,
                        TotalRequests: t,
                        Error4xxCount: kvp.Value.Err4xx,
                        Error5xxCount: kvp.Value.Err5xx,
                        ErrorRatePercent: t > 0 ? Math.Round((double)errs / t * 100.0, 1) : 0.0,
                        AvgLatencyMs: t > 0 ? Math.Round(kvp.Value.TotalLatencyMs / t, 1) : 0.0,
                        MaxLatencyMs: Math.Round(kvp.Value.MaxLatencyMs, 1)
                    );
                }
            })
            .OrderByDescending(r => r.Error5xxCount)
            .ThenByDescending(r => r.Error4xxCount)
            .ThenByDescending(r => r.AvgLatencyMs)
            .Take(Math.Clamp(topRouteCount, 1, 50))
            .ToList();

        return new ApiTelemetrySnapshotDto(
            UptimeSeconds: Math.Round((DateTime.UtcNow - _startedAtUtc).TotalSeconds, 0),
            TotalRequests: total,
            Status2xxCount: s2xx,
            Status4xxCount: s4xx,
            Status5xxCount: s5xx,
            ErrorRatePercent: errorRate,
            ServerErrorRatePercent: serverErrorRate,
            AvgLatencyMs: avgLatency,
            P95LatencyMs: p95Latency,
            RecentWindowCount: samples.Count,
            ErrorsLast5Min: errorsLast5Min,
            TopRoutes: topRoutes
        );
    }
}
