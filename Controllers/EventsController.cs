using GameInventoryApi.DTOs;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/events")]
public class EventsController : ControllerBase
{
    private readonly IGameEventService _eventService;

    public EventsController(IGameEventService eventService)
    {
        _eventService = eventService;
    }

    // ── Player Endpoints ──────────────────────────────────────────────────────

    [HttpGet]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<PlayerEventsOverviewDto>> GetMyEvents()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrEmpty(playerId))
            return Unauthorized();

        var overview = await _eventService.GetPlayerEventsOverviewAsync(playerId);
        return Ok(overview);
    }

    [HttpPost("login7/claim/{day:int}")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<EventActionResultDto>> ClaimLogin7Day(int day)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrEmpty(playerId))
            return Unauthorized();

        var result = await _eventService.ClaimLoginDayAsync(playerId, day);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("ascension/claim/{level:int}")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<EventActionResultDto>> ClaimAscension(int level)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrEmpty(playerId))
            return Unauthorized();

        var result = await _eventService.ClaimAscensionRewardAsync(playerId, level);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("visit/go")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<EventActionResultDto>> VisitWebsiteGo()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrEmpty(playerId))
            return Unauthorized();

        var result = await _eventService.RecordWebsiteVisitAsync(playerId);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("visit/claim")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<EventActionResultDto>> ClaimVisitWebsite()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrEmpty(playerId))
            return Unauthorized();

        var result = await _eventService.ClaimWebsiteRewardAsync(playerId);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    // ── Admin Endpoints (View / Re-activate / Deactivate Events) ─────────────

    [HttpGet("admin")]
    [RequirePermission("rewards.view", "rewards.manage", "content.manage", "system.config", "dashboard.view")]
    public async Task<ActionResult<List<AdminEventConfigDto>>> GetAdminEvents()
    {
        var configs = await _eventService.GetAdminEventConfigsAsync();
        return Ok(configs);
    }

    [HttpPost("admin/{eventKey}/activate")]
    [RequirePermission("rewards.manage", "content.manage", "system.config")]
    public async Task<ActionResult<AdminEventConfigDto>> ActivateEvent(
        string eventKey,
        [FromBody] ActivateEventRequestDto? dto = null)
    {
        var (success, error, config) = await _eventService.ActivateEventAsync(
            eventKey,
            dto?.DurationDays,
            dto?.ResetCycle ?? true);

        if (!success)
            return BadRequest(new { message = error });

        return Ok(config);
    }

    [HttpPost("admin/{eventKey}/deactivate")]
    [RequirePermission("rewards.manage", "content.manage", "system.config")]
    public async Task<ActionResult<AdminEventConfigDto>> DeactivateEvent(string eventKey)
    {
        var (success, error, config) = await _eventService.DeactivateEventAsync(eventKey);
        if (!success)
            return BadRequest(new { message = error });

        return Ok(config);
    }
}
