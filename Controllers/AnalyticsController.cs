using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AnalyticsController : ControllerBase
{
    private readonly IBalanceAnalyticsService _analyticsService;

    public AnalyticsController(IBalanceAnalyticsService analyticsService)
    {
        _analyticsService = analyticsService;
    }

    /// <summary>
    /// GET /api/analytics/balance
    /// Calculates Total Matches, Pick Count, Pick Rate, Win Rate, Survival Rate, Avg Damage
    /// grouped by UnitUId, WeaponId, TrinketId, and SkillId.
    /// Filterable by patchVersion, mode, and fromDate / toDate.
    /// </summary>
    [HttpGet("balance")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<BalanceAnalyticsResponseDto>> GetBalance(
        [FromQuery] string? patchVersion,
        [FromQuery] string? mode,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate)
    {
        var filter = new BalanceAnalyticsFilterDto
        {
            PatchVersion = patchVersion,
            Mode = mode,
            FromDate = fromDate,
            ToDate = toDate
        };

        var result = await _analyticsService.GetBalanceMetricsAsync(filter);
        return Ok(result);
    }

    /// <summary>
    /// POST /api/analytics/telemetry
    /// Telemetry ingestion endpoint for game servers and telemetry collectors.
    /// </summary>
    [HttpPost("telemetry")]
    [RequirePermission(true, "balance.manage")]
    public async Task<ActionResult<MatchUnitTelemetry>> IngestTelemetry([FromBody] MatchUnitTelemetry telemetry)
    {
        if (telemetry == null || telemetry.Units == null || telemetry.Units.Count == 0)
        {
            return BadRequest(new { message = "telemetry_units_empty" });
        }

        var saved = await _analyticsService.RecordTelemetryAsync(telemetry);
        return Ok(saved);
    }

    /// <summary>
    /// GET /api/analytics/self-test
    /// Development-only self-verification endpoint for Admin to validate telemetry aggregation,
    /// outlier thresholds, and read-only game version retrieval without leaving test data in MongoDB.
    /// </summary>
    [HttpGet("self-test")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SelfTest(
        [FromServices] IGameVersionService versionService,
        [FromServices] IMongoRepository<MatchUnitTelemetry> telemetryRepo,
        [FromServices] IHostEnvironment env)
    {
        if (!env.IsDevelopment())
        {
            return NotFound();
        }

        var logs = new List<string>();
        var seededIds = new List<string>();
        try
        {
            // Seed a self-test telemetry batch with known values
            string testPatch = $"test_patch_{Guid.NewGuid():N}";
            for (int i = 1; i <= 10; i++)
            {
                string winner = i <= 6 ? "player1" : "player2";
                var t = new MatchUnitTelemetry
                {
                    MatchId = $"test_m_{i}",
                    MatchHistoryId = $"test_h_{i}",
                    PatchVersion = testPatch,
                    Mode = "pvp",
                    WinnerId = winner,
                    CreatedAt = DateTime.UtcNow,
                    Units = new List<UnitTelemetryItem>
                    {
                        new() { PlayerId = "player1", UnitUId = 1, WeaponId = 1, TrinketId = 1, SkillIds = [1001], Survived = (i <= 5), DamageDealt = 120 },
                        new() { PlayerId = "player2", UnitUId = 2, WeaponId = 2, TrinketId = 2, SkillIds = [1002], Survived = (i > 8), DamageDealt = 40 }
                    }
                };
                var saved = await _analyticsService.RecordTelemetryAsync(t);
                if (!string.IsNullOrEmpty(saved.Id))
                {
                    seededIds.Add(saved.Id);
                }
            }
            logs.Add("Seeded 10 test match telemetry records.");

            // 1. Verify GET calculation
            var filter = new BalanceAnalyticsFilterDto { PatchVersion = testPatch, Mode = "pvp" };
            var metrics = await _analyticsService.GetBalanceMetricsAsync(filter);

            if (metrics.TotalMatches != 10) throw new Exception($"TotalMatches expected 10, got {metrics.TotalMatches}");
            logs.Add($"TotalMatches: {metrics.TotalMatches} (PASS)");

            var u1 = metrics.Units.FirstOrDefault(u => u.Id == 1);
            if (u1 == null || u1.PickCount != 10 || u1.WinRate != 0.6 || !u1.IsOutlier)
                throw new Exception($"Unit 1 metrics mismatch: PickCount={u1?.PickCount}, WinRate={u1?.WinRate}, IsOutlier={u1?.IsOutlier}");
            logs.Add($"Unit 1 (WinRate={u1.WinRate:P0}, PickCount={u1.PickCount}, IsOutlier={u1.IsOutlier}) (PASS)");

            var u2 = metrics.Units.FirstOrDefault(u => u.Id == 2);
            if (u2 == null || u2.PickCount != 10 || u2.WinRate != 0.4 || !u2.IsOutlier)
                throw new Exception($"Unit 2 metrics mismatch: PickCount={u2?.PickCount}, WinRate={u2?.WinRate}, IsOutlier={u2?.IsOutlier}");
            logs.Add($"Unit 2 (WinRate={u2.WinRate:P0}, PickCount={u2.PickCount}, IsOutlier={u2.IsOutlier}) (PASS)");

            // 2. Verify Game Version retrieval (read-only; never overwrite live GameVersionConfig)
            var currentVer = await versionService.GetVersionConfigAsync();
            if (string.IsNullOrWhiteSpace(currentVer.LatestVersion))
                throw new Exception("Current GameVersion LatestVersion is empty.");
            logs.Add($"GameVersion read-only check: v{currentVer.LatestVersion} (min v{currentVer.MinSupportedVersion}) (PASS)");

            return Ok(new { success = true, logs });
        }
        catch (Exception ex)
        {
            logs.Add($"FAIL: {ex.Message}");
            return StatusCode(500, new { success = false, error = ex.Message, logs });
        }
        finally
        {
            foreach (var id in seededIds)
            {
                try
                {
                    await telemetryRepo.DeleteAsync(id);
                }
                catch
                {
                    // Best-effort cleanup of self-test telemetry records
                }
            }
        }
    }
}
