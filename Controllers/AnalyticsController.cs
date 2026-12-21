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
    private readonly IBalanceDraftService _draftService;

    public AnalyticsController(
        IBalanceAnalyticsService analyticsService,
        IBalanceDraftService draftService)
    {
        _analyticsService = analyticsService;
        _draftService = draftService;
    }

    /// <summary>
    /// GET /api/analytics/balance
    /// Calculates Total Matches, Pick Count, Pick Rate, Win Rate, Survival Rate, Avg Damage
    /// grouped by UnitUId, WeaponId, TrinketId, and SkillId.
    /// Filterable by patchVersion, mode, fromDate / toDate, and sinceLastUpdate (anchors from active version baseline).
    /// </summary>
    [HttpGet("balance")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<BalanceAnalyticsResponseDto>> GetBalance(
        [FromQuery] string? patchVersion,
        [FromQuery] string? mode,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] bool sinceLastUpdate = false)
    {
        var filter = new BalanceAnalyticsFilterDto
        {
            PatchVersion = patchVersion,
            Mode = mode,
            FromDate = fromDate,
            ToDate = toDate,
            SinceLastUpdate = sinceLastUpdate
        };

        var result = await _analyticsService.GetBalanceMetricsAsync(filter);
        return Ok(result);
    }

    /// <summary>
    /// GET /api/analytics/balance/snapshots
    /// Lists saved per-version balance snapshots ordered newest first.
    /// </summary>
    [HttpGet("balance/snapshots")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<List<BalanceSnapshotSummaryDto>>> GetBalanceSnapshots(
        [FromQuery] string? patchVersion = null)
    {
        var snapshots = await _analyticsService.GetSnapshotsAsync(patchVersion);
        return Ok(snapshots);
    }

    /// <summary>
    /// GET /api/analytics/balance/snapshots/{id}
    /// Retrieves full saved balance snapshot metrics by ID.
    /// </summary>
    [HttpGet("balance/snapshots/{id}")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<BalanceSnapshotDetailDto>> GetBalanceSnapshotById(string id)
    {
        var snapshot = await _analyticsService.GetSnapshotByIdAsync(id);
        if (snapshot == null)
        {
            return NotFound(new { message = "balance_snapshot_not_found" });
        }
        return Ok(snapshot);
    }

    /// <summary>
    /// POST /api/analytics/balance/snapshots
    /// Captures a persistent balance snapshot for a version/time window and optionally resets the post-update baseline.
    /// </summary>
    [HttpPost("balance/snapshots")]
    [RequirePermission("balance.manage")]
    public async Task<ActionResult<BalanceSnapshotDetailDto>> CreateBalanceSnapshot(
        [FromBody] CreateBalanceSnapshotDto dto)
    {
        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        var created = await _analyticsService.CreateSnapshotAsync(dto ?? new CreateBalanceSnapshotDto(), adminUsername);
        return Ok(created);
    }

    /// <summary>
    /// POST /api/analytics/balance/snapshots/backfill
    /// Backfills per-version balance snapshots across all closed official release windows (idempotent).
    /// </summary>
    [HttpPost("balance/snapshots/backfill")]
    [RequirePermission("balance.manage")]
    public async Task<ActionResult<List<BalanceSnapshotSummaryDto>>> BackfillBalanceSnapshots()
    {
        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        var snapshots = await _analyticsService.BackfillOfficialVersionSnapshotsAsync(adminUsername);
        return Ok(snapshots);
    }

    /// <summary>
    /// DELETE /api/analytics/balance/snapshots/{id}
    /// Deletes a saved balance snapshot.
    /// </summary>
    [HttpDelete("balance/snapshots/{id}")]
    [RequirePermission("balance.manage")]
    public async Task<IActionResult> DeleteBalanceSnapshot(string id)
    {
        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        var deleted = await _analyticsService.DeleteSnapshotAsync(id, adminUsername);
        if (!deleted)
        {
            return NotFound(new { message = "balance_snapshot_not_found" });
        }
        return Ok(new { deleted = true, id });
    }

    /// <summary>
    /// GET /api/analytics/balance/compare
    /// Compares a base version snapshot against another snapshot or live post-update metrics of the active version.
    /// </summary>
    [HttpGet("balance/compare")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<BalanceComparisonResponseDto>> CompareBalanceVersions(
        [FromQuery] string baseSnapshotId,
        [FromQuery] string? targetSnapshotId = null,
        [FromQuery] bool targetLive = false,
        [FromQuery] string? mode = null)
    {
        if (string.IsNullOrWhiteSpace(baseSnapshotId))
        {
            return BadRequest(new { message = "base_snapshot_id_required" });
        }

        var comparison = await _analyticsService.CompareAsync(baseSnapshotId, targetSnapshotId, targetLive, mode);
        if (comparison == null)
        {
            return NotFound(new { message = "comparison_snapshot_not_found" });
        }

        return Ok(comparison);
    }

    /// <summary>
    /// GET /api/analytics/balance/drafts/active
    /// Returns the currently active staged balance patch draft (not live yet), or null if none exists.
    /// </summary>
    [HttpGet("balance/drafts/active")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<BalancePatchDraft?>> GetActiveBalanceDraft()
    {
        var draft = await _draftService.GetActiveDraftAsync();
        return Ok(draft);
    }

    /// <summary>
    /// GET /api/analytics/balance/drafts/history
    /// Lists recent balance patch drafts (DRAFT / APPLIED / DISCARDED).
    /// </summary>
    [HttpGet("balance/drafts/history")]
    [RequirePermission("balance.view", "balance.manage")]
    public async Task<ActionResult<List<BalancePatchDraft>>> GetBalanceDraftHistory()
    {
        var history = await _draftService.GetDraftHistoryAsync();
        return Ok(history);
    }

    /// <summary>
    /// POST /api/analytics/balance/drafts/items
    /// Stages or updates a unit/weapon/trinket stat adjustment in the active balance draft (never mutates live DB).
    /// </summary>
    [HttpPost("balance/drafts/items")]
    [RequirePermission("balance.manage")]
    public async Task<IActionResult> UpsertBalanceDraftItem([FromBody] UpsertBalanceDraftItemDto dto)
    {
        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        try
        {
            var draft = await _draftService.UpsertDraftItemAsync(dto, adminUsername);
            return Ok(draft);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// DELETE /api/analytics/balance/drafts/{draftId}/items/{itemId}
    /// Removes a single staged item from the active draft.
    /// </summary>
    [HttpDelete("balance/drafts/{draftId}/items/{itemId}")]
    [RequirePermission("balance.manage")]
    public async Task<IActionResult> RemoveBalanceDraftItem(string draftId, string itemId)
    {
        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        var updated = await _draftService.RemoveDraftItemAsync(draftId, itemId, adminUsername);
        if (updated == null) return NotFound(new { message = "balance_draft_not_found" });
        return Ok(updated);
    }

    /// <summary>
    /// DELETE /api/analytics/balance/drafts/{draftId}
    /// Discards the active balance draft without affecting live definitions.
    /// </summary>
    [HttpDelete("balance/drafts/{draftId}")]
    [RequirePermission("balance.manage")]
    public async Task<IActionResult> DiscardBalanceDraft(string draftId)
    {
        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        var discarded = await _draftService.DiscardDraftAsync(draftId, adminUsername);
        if (discarded == null) return NotFound(new { message = "balance_draft_not_found" });
        return Ok(discarded);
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
