using GameInventoryApi.DTOs;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[AllowAnonymous]
public class SystemController : ControllerBase
{
    private readonly IGameVersionService _gameVersionService;
    private readonly ISystemConfigService _systemConfigService;

    public SystemController(
        IGameVersionService gameVersionService,
        ISystemConfigService systemConfigService)
    {
        _gameVersionService = gameVersionService;
        _systemConfigService = systemConfigService;
    }

    /// <summary>
    /// GET /api/system/version
    /// Public endpoint for game clients, mobile app, and launchers to inspect version metadata.
    /// Returns LatestVersion, MinSupportedVersion, DownloadUrl, PatchNotes, and UpdatedAt.
    /// </summary>
    [HttpGet("version")]
    public async Task<ActionResult<GameVersionDto>> GetVersion()
    {
        var version = await _gameVersionService.GetVersionConfigAsync();
        return Ok(version);
    }

    /// <summary>
    /// GET /api/system/config
    /// Public read-only endpoint for game clients and web portals to inspect Maintenance Banner & Feature Flags.
    /// </summary>
    [HttpGet("config")]
    public async Task<ActionResult<PublicSystemConfigDto>> GetPublicConfig()
    {
        var cfg = await _systemConfigService.GetConfigAsync();
        return Ok(new PublicSystemConfigDto(
            cfg.MaintenanceMode,
            cfg.MaintenanceTitle,
            cfg.MaintenanceMessage,
            cfg.MaintenanceEstimatedEndUtc,
            cfg.EnableRankedQueue,
            cfg.EnableFriendlyMatches,
            cfg.EnableGachaSummons,
            cfg.EnableTopUpStore,
            cfg.UpdatedAt));
    }
}
