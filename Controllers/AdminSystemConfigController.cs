using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/admin/system-config")]
public class AdminSystemConfigController : ControllerBase
{
    private readonly ISystemConfigService _systemConfigService;

    public AdminSystemConfigController(ISystemConfigService systemConfigService)
    {
        _systemConfigService = systemConfigService;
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
        var actorUsername = User.FindFirstValue(JwtRegisteredClaimNames.UniqueName)
            ?? User.FindFirstValue(ClaimTypes.Name)
            ?? User.Identity?.Name
            ?? "Admin";
        var actorRole = User.FindFirstValue(ClaimTypes.Role) ?? "Admin";

        var updated = await _systemConfigService.UpdateConfigAsync(dto, actorUsername, actorRole);
        return Ok(updated);
    }
}
