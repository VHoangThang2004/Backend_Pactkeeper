using System.IdentityModel.Tokens.Jwt;
using System.Net.NetworkInformation;
using System.Security.Claims;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Utils;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace GameInventoryApi.Controllers;

public record SetGamePortLockRequestDto(bool Locked, string? Rationale = null);

[ApiController]
[Route("api/admin/system-config")]
[SkipClientVersionGate]
public class AdminSystemConfigController : ControllerBase
{
    private readonly ISystemConfigService _systemConfigService;
    private readonly IMatchSessionService _matchSessionService;
    private readonly ServerConfig _serverConfig;

    public AdminSystemConfigController(
        ISystemConfigService systemConfigService,
        IMatchSessionService matchSessionService,
        IOptions<ServerConfig> serverConfig)
    {
        _systemConfigService = systemConfigService;
        _matchSessionService = matchSessionService;
        _serverConfig = serverConfig.Value;
    }

    [HttpGet]
    [RequirePermission("system.config", "dashboard.view")]
    public async Task<ActionResult<SystemConfig>> GetConfig()
    {
        var config = await _systemConfigService.GetConfigAsync();
        return Ok(config);
    }

    [HttpPut]
    [RequirePermission("system.config")]
    public async Task<ActionResult<SystemConfig>> UpdateConfig([FromBody] UpdateSystemConfigRequestDto dto)
    {
        var (actorUsername, actorRole) = GetActor();
        var updated = await _systemConfigService.UpdateConfigAsync(dto, actorUsername, actorRole);
        return Ok(updated);
    }

    // Every port in the configured range: locked or not, and what is on it right now.
    // "bound-by-other-process" = no match owns it but something on THIS host listens on it (orphan server?) —
    // the matchmaker skips such ports. Only meaningful when called on the VPS backend.
    [HttpGet("game-ports")]
    [RequirePermission("system.config", "dashboard.view")]
    public async Task<IActionResult> GetGamePorts()
    {
        var unlocked = _systemConfigService.GetUnlockedGamePorts(await _systemConfigService.GetConfigAsync()).ToHashSet();
        var live = (await _matchSessionService.GetAllAsync())
            .Where(m => m.Status is "pending" or "active" or "finishing" or "stopping")
            .GroupBy(m => m.ServerPort)
            .ToDictionary(g => g.Key, g => g.First());
        // Read-only listener lists — probing by binding could steal a port from a server that is just starting
        var ip = IPGlobalProperties.GetIPGlobalProperties();
        var bound = ip.GetActiveTcpListeners().Concat(ip.GetActiveUdpListeners()).Select(e => e.Port).ToHashSet();

        return Ok(_serverConfig.GetAllGamePorts().Select(port =>
        {
            live.TryGetValue(port, out var match);
            return new
            {
                port,
                locked = !unlocked.Contains(port),
                status = match != null ? "in-use" : bound.Contains(port) ? "bound-by-other-process" : "free",
                matchId = match?.MatchId,
                mode = match?.Mode
            };
        }));
    }

    // Locking only stops NEW matches on the port; a running match keeps it until it ends (use force-stop to kill it).
    [HttpPatch("game-ports/{port:int}")]
    [RequirePermission("system.config")]
    public async Task<IActionResult> SetGamePortLock(int port, [FromBody] SetGamePortLockRequestDto dto)
    {
        if (!_serverConfig.GetAllGamePorts().Contains(port))
            return BadRequest(new { message = "port_outside_game_port_range" });

        var (actorUsername, actorRole) = GetActor();
        var updated = await _systemConfigService.SetGamePortLockedAsync(port, dto.Locked, dto.Rationale, actorUsername, actorRole);
        return Ok(new { port, locked = dto.Locked, unlockedGamePorts = _systemConfigService.GetUnlockedGamePorts(updated) });
    }

    private (string Username, string Role) GetActor() => (
        User.FindFirstValue(JwtRegisteredClaimNames.UniqueName)
            ?? User.FindFirstValue(ClaimTypes.Name)
            ?? User.Identity?.Name
            ?? "Admin",
        User.FindFirstValue(ClaimTypes.Role) ?? "Admin");
}
