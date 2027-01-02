using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize]
[SkipClientVersionGate]
public class AdminController : ControllerBase
{
    private readonly IMatchSessionService _matchSessionService;
    private readonly IMatchQueueService _matchQueueService;
    private readonly ServerState _serverState;
    private readonly IUserPresenceTracker _presenceTracker;
    private readonly IGameVersionService _gameVersionService;

    public AdminController(
        IMatchSessionService matchSessionService,
        IMatchQueueService matchQueueService,
        ServerState serverState,
        IUserPresenceTracker presenceTracker,
        IGameVersionService gameVersionService)
    {
        _matchSessionService = matchSessionService;
        _matchQueueService = matchQueueService;
        _serverState = serverState;
        _presenceTracker = presenceTracker;
        _gameVersionService = gameVersionService;
    }

    [HttpGet("online-players")]
    [RequirePermission("dashboard.view", "players.view", "matches.view", "support.chat")]
    public IActionResult GetOnlinePlayers()
    {
        var onlinePlayers = _presenceTracker.GetAllOnlineStatuses();
        return Ok(new
        {
            onlinePlayers,
            count = onlinePlayers.Count
        });
    }

    [HttpGet("system-state")]
    [RequirePermission("dashboard.view", "server.killswitch", "system.config")]
    public IActionResult GetSystemState()
    {
        return Ok(new
        {
            loginBlocked = _serverState.LoginBlocked,
            matchmakingBlocked = _serverState.MatchmakingBlocked
        });
    }
    
    [HttpPost("force-stop-all")]
    [RequirePermission("server.killswitch")]
    public async Task<IActionResult> ForceReset()
    {
        await _matchSessionService.EndAllMatchesAsync();
        await _matchQueueService.ClearAllQueueAsync();
        return Ok(new { message = "All matches ended and queue cleared." });
    }

    [HttpPost("update-login-status")]
    [RequirePermission("server.killswitch")]
    public IActionResult UpdateLoginStatus([FromBody] bool blocked)
    {
        _serverState.LoginBlocked = blocked;
        return Ok(new { message = $"Login {(blocked ? "blocked" : "unblocked")}." });
    }

    [HttpPost("update-queue-status")]
    [RequirePermission("server.killswitch")]
    public IActionResult UpdateQueueStatus([FromBody] bool blocked)
    {
        _serverState.MatchmakingBlocked = blocked;
        return Ok(new { message = $"Queue {(blocked ? "blocked" : "unblocked")}." });
    }

    /// <summary>
    /// PUT /api/admin/game-version
    /// Updates live game version, minimum supported version, download link, and patch notes.
    /// Optionally auto-archives a BalanceVersionSnapshot for the closing version and starts a new Flow 5 baseline window.
    /// </summary>
    [HttpPut("game-version")]
    [RequirePermission("balance.manage", "system.config")]
    public async Task<ActionResult<GameVersionDto>> UpdateGameVersion(
        [FromBody] UpdateGameVersionDto dto,
        [FromServices] IBalanceAnalyticsService analyticsService)
    {
        if (string.IsNullOrWhiteSpace(dto.LatestVersion) || string.IsNullOrWhiteSpace(dto.MinSupportedVersion))
        {
            return BadRequest(new { message = "latest_version_and_min_supported_version_required" });
        }

        var adminUsername = User.Identity?.Name
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
            ?? User.FindFirst("unique_name")?.Value
            ?? "Admin";

        var previousVersion = await _gameVersionService.GetVersionConfigAsync();
        BalanceSnapshotDetailDto? archivedSnapshot = null;

        if (dto.SnapshotPreviousVersion && !string.IsNullOrWhiteSpace(previousVersion?.LatestVersion))
        {
            var prevVer = previousVersion.LatestVersion.Trim();
            var nextVer = dto.LatestVersion.Trim();
            var windowStart = previousVersion.BalanceWindowStartUtc != default
                ? previousVersion.BalanceWindowStartUtc
                : previousVersion.UpdatedAt;

            archivedSnapshot = await analyticsService.CreateSnapshotAsync(new CreateBalanceSnapshotDto
            {
                PatchVersion = prevVer,
                Label = string.Equals(prevVer, nextVer, StringComparison.OrdinalIgnoreCase)
                    ? $"v{prevVer} Archive (Before Re-publish)"
                    : $"v{prevVer} Final (Before v{nextVer})",
                Mode = "ALL",
                FromDate = windowStart != default ? windowStart : null,
                ToDate = DateTime.UtcNow,
                SinceLastUpdate = false,
                ResetBalanceBaseline = false,
                TriggerType = "AUTO_ON_VERSION_PUBLISH",
                PatchNotes = previousVersion.PatchNotes
            }, adminUsername);
        }

        var updated = await _gameVersionService.UpdateVersionConfigAsync(dto, adminUsername);
        if (archivedSnapshot != null)
        {
            updated.ArchivedSnapshotId = archivedSnapshot.Id;
            updated.ArchivedPatchVersion = archivedSnapshot.PatchVersion;
        }

        return Ok(updated);
    }
}
