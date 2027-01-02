using System.Diagnostics;
using GameInventoryApi.Services;
using GameInventoryApi.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GameInventoryApi.Controllers;

// Live VPS health for the admin dashboard: host CPU/RAM/uptime from /proc (Linux only),
// MongoDB ping health, and CPU/RAM of the backend process and of every running match server process.
[ApiController]
[Route("api/admin/server-health")]
[RequirePermission("dashboard.view")]
[SkipClientVersionGate]
public class ServerHealthController : ControllerBase
{
    private const int SampleMs = 500;
    private readonly IMatchSessionService _matchSessionService;
    private readonly IMongoDatabase _database;
    private readonly ApiTelemetryTracker _telemetryTracker;

    public ServerHealthController(
        IMatchSessionService matchSessionService,
        IMongoDatabase database,
        ApiTelemetryTracker telemetryTracker)
    {
        _matchSessionService = matchSessionService;
        _database = database;
        _telemetryTracker = telemetryTracker;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var dbConnected = false;
        double? dbPingMs = null;
        string? dbError = null;
        var dbName = _database.DatabaseNamespace.DatabaseName;

        var dbSw = Stopwatch.StartNew();
        try
        {
            using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            pingCts.CancelAfter(TimeSpan.FromSeconds(3));
            await _database.RunCommandAsync<BsonDocument>(
                new BsonDocument("ping", 1),
                cancellationToken: pingCts.Token);
            dbSw.Stop();
            dbConnected = true;
            dbPingMs = Math.Round(dbSw.Elapsed.TotalMilliseconds, 1);
        }
        catch (Exception ex)
        {
            dbSw.Stop();
            dbConnected = false;
            dbError = ex.Message;
        }

        var live = dbConnected
            ? (await _matchSessionService.GetAllAsync())
                .Where(m => m.Status is "pending" or "active" or "finishing" or "stopping") // stopping = process may still be alive
                .ToList()
            : [];

        // First sample
        var sw = Stopwatch.StartNew();
        var cpu1 = ReadCpuTicks();
        using var self = Process.GetCurrentProcess();
        var selfCpu1 = self.TotalProcessorTime;
        var procs = new List<(string MatchId, int Port, string Mode, Process? Proc, TimeSpan Cpu1)>();
        foreach (var m in live)
        {
            Process? p = null;
            var t = TimeSpan.Zero;
            try
            {
                if (m.ProcessId > 0)
                {
                    p = Process.GetProcessById(m.ProcessId);
                    t = p.TotalProcessorTime;
                }
            }
            catch { p = null; } // process already gone
            procs.Add((m.MatchId, m.ServerPort, m.Mode, p, t));
        }

        await Task.Delay(SampleMs, cancellationToken);

        // Second sample
        var cpu2 = ReadCpuTicks();
        var elapsedMs = sw.Elapsed.TotalMilliseconds; // real gap, Delay can overshoot SampleMs
        var cores = Environment.ProcessorCount;
        double PctOf(TimeSpan before, TimeSpan after) =>
            Math.Round((after - before).TotalMilliseconds / (elapsedMs * cores) * 100, 1);

        self.Refresh();
        var matches = procs.Select(x =>
        {
            double? cpu = null; double? ramMb = null; var alive = false;
            try
            {
                if (x.Proc != null)
                {
                    x.Proc.Refresh();
                    alive = !x.Proc.HasExited;
                    if (alive)
                    {
                        cpu = PctOf(x.Cpu1, x.Proc.TotalProcessorTime);
                        ramMb = Math.Round(x.Proc.WorkingSet64 / 1048576.0, 1);
                    }
                }
            }
            catch { alive = false; }
            return new { matchId = x.MatchId, port = x.Port, mode = x.Mode, alive, cpuPercent = cpu, ramMb };
        }).ToList();
        foreach (var x in procs) x.Proc?.Dispose();

        var mem = ReadMemInfo();
        double? hostCpu = null;
        if (cpu1 != null && cpu2 != null)
        {
            var total = cpu2.Value.Total - cpu1.Value.Total;
            var idle = cpu2.Value.Idle - cpu1.Value.Idle;
            if (total > 0) hostCpu = Math.Round((1 - (double)idle / total) * 100, 1);
        }

        return Ok(new
        {
            sampledAtUtc = DateTime.UtcNow,
            host = new
            {
                cpuCores = cores,
                cpuPercent = hostCpu,
                ramTotalMb = mem?.TotalMb,
                ramUsedMb = mem == null ? (double?)null : mem.Value.TotalMb - mem.Value.AvailableMb,
                uptimeSeconds = ReadUptime(),
                loadAverage1m = ReadLoad1m()
            },
            backend = new
            {
                cpuPercent = PctOf(selfCpu1, self.TotalProcessorTime),
                ramMb = Math.Round(self.WorkingSet64 / 1048576.0, 1)
            },
            database = new
            {
                connected = dbConnected,
                databaseName = dbName,
                pingMs = dbPingMs,
                error = dbError
            },
            api = _telemetryTracker.GetSnapshot(8),
            matchServers = matches
        });
    }

    // /proc/stat first line: cpu user nice system idle iowait irq softirq steal ...
    private static (long Total, long Idle)? ReadCpuTicks()
    {
        try
        {
            var parts = System.IO.File.ReadLines("/proc/stat").First()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(long.Parse).ToArray();
            var idle = parts[3] + (parts.Length > 4 ? parts[4] : 0);
            return (parts.Take(8).Sum(), idle);
        }
        catch { return null; }
    }

    private static (double TotalMb, double AvailableMb)? ReadMemInfo()
    {
        try
        {
            var kv = System.IO.File.ReadAllLines("/proc/meminfo")
                .Select(l => l.Split(':'))
                .Where(a => a.Length == 2)
                .ToDictionary(a => a[0].Trim(), a => double.Parse(a[1].Trim().Split(' ')[0]));
            return (Math.Round(kv["MemTotal"] / 1024, 0), Math.Round(kv["MemAvailable"] / 1024, 0));
        }
        catch { return null; }
    }

    private static double? ReadUptime()
    {
        try
        {
            return Math.Round(double.Parse(System.IO.File.ReadAllText("/proc/uptime").Split(' ')[0],
                System.Globalization.CultureInfo.InvariantCulture));
        }
        catch { return null; }
    }

    private static double? ReadLoad1m()
    {
        try
        {
            return double.Parse(System.IO.File.ReadAllText("/proc/loadavg").Split(' ')[0],
                System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return null; }
    }
}