using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Player")]
public class PlayerProfileController : ControllerBase
{
    private readonly IPlayerProfileService _service;
    private readonly IGameEventService _eventService;

    public PlayerProfileController(IPlayerProfileService service, IGameEventService eventService)
    {
        _service = service;
        _eventService = eventService;
    }

    [HttpGet]
    public async Task<ActionResult<PlayerProfile>> GetMyProfile()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var profile = await _service.GetByFilterAsync(p => p.PlayerId == playerId);

        if (profile == null)
        {
            await _service.CreateInitialProfileAsync(playerId, User.Identity?.Name ?? "Player");
            profile = await _service.GetByFilterAsync(p => p.PlayerId == playerId);
        }

        try { await _eventService.RecordDailyLoginAsync(playerId); }
        catch { /* non-blocking daily login tracking */ }

        return Ok(profile);
    }

    [HttpPatch("avatar")]
    public async Task<ActionResult> UpdateAvatar([FromBody] UpdateAvatarDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.SetAvatarAsync(playerId, dto.AvatarId);
        return success ? NoContent() : BadRequest(error);
    }

    [HttpGet("avatar/{playerId}")]
    public async Task<ActionResult<PlayerAvatarDto>> GetAvatar(string playerId)
    {
        if (string.IsNullOrWhiteSpace(playerId))
            return BadRequest("Player id is required.");

        var profile = await _service.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null)
            return NotFound();

        return Ok(new PlayerAvatarDto(profile.PlayerId, profile.AvatarId));
    }

    [HttpPatch("signature")]
    public async Task<ActionResult> UpdateSignature([FromBody] UpdateSignatureDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.SetSignatureAsync(playerId, dto.Signature);
        return success ? NoContent() : BadRequest(error);
    }

    [HttpPatch("representative")]
    public async Task<ActionResult> UpdateRepresentative([FromBody] UpdateRepresentativeDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.SetRepresentativeAsync(playerId, dto.UnitId);
        return success ? NoContent() : BadRequest(error);
    }

    // GET /api/playerprofile/units
    [HttpGet("units")]
    public async Task<ActionResult<List<UnitConfigDto>>> GetMyUnits()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var units = await _service.GetAllUnitConfigsAsync(playerId);
        return Ok(units);
    }

    // GET /api/playerprofile/unit/{ownedUnitId}
    [HttpGet("unit/{ownedUnitId}")]
    public async Task<ActionResult<UnitConfigDto>> GetMyUnit(string ownedUnitId)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var unit = await _service.GetUnitConfigAsync(playerId, ownedUnitId);
        if (unit == null) return NotFound();
        return Ok(unit);
    }

    // GET /api/playerprofile/weapons
    [HttpGet("weapons")]
    public async Task<ActionResult<List<OwnedWeaponResultDto>>> GetMyWeapons()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var result = await _service.GetAllOwnedWeaponsAsync(playerId);
        return Ok(result);
    }

    // GET /api/playerprofile/trinkets
    [HttpGet("trinkets")]
    public async Task<ActionResult<List<OwnedTrinketResultDto>>> GetMyTrinkets()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var result = await _service.GetAllOwnedTrinketsAsync(playerId);
        return Ok(result);
    }

    // PATCH /api/playerprofile/unit/{ownedUnitId}/movement-skill
    [HttpPatch("unit/{ownedUnitId}/movement-skill")]
    public async Task<ActionResult> UpdateMovementSkill(string ownedUnitId, [FromBody] UpdateSkillDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.UpdateUnitMovementSkillAsync(playerId, ownedUnitId, dto.SkillId);
        return success ? NoContent() : BadRequest(error);
    }

    // PATCH /api/playerprofile/unit/{ownedUnitId}/class-skill
    [HttpPatch("unit/{ownedUnitId}/class-skill")]
    public async Task<ActionResult> UpdateClassSkill(string ownedUnitId, [FromBody] UpdateSkillDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.UpdateUnitClassSkillAsync(playerId, ownedUnitId, dto.SkillId);
        return success ? NoContent() : BadRequest(error);
    }

    // PATCH /api/playerprofile/unit/{ownedUnitId}/weapon
    [HttpPatch("unit/{ownedUnitId}/weapon")]
    public async Task<ActionResult> UpdateWeapon(string ownedUnitId, [FromBody] UpdateUnitWeaponDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.UpdateUnitWeaponAsync(playerId, ownedUnitId, dto.OwnedWeaponId);
        return success ? NoContent() : BadRequest(error);
    }

    // PATCH /api/playerprofile/unit/{ownedUnitId}/trinket
    [HttpPatch("unit/{ownedUnitId}/trinket")]
    public async Task<ActionResult> UpdateTrinket(string ownedUnitId, [FromBody] UpdateUnitTrinketDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var (success, error) = await _service.UpdateUnitTrinketAsync(playerId, ownedUnitId, dto.OwnedTrinketId);
        return success ? NoContent() : BadRequest(error);
    }

    // POST /api/playerprofile/weapons/by-class
    [HttpPost("weapons/by-class")]
    public async Task<ActionResult<List<OwnedWeaponResultDto>>> GetWeaponsByClass([FromBody] ClassIdFilterDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var result = await _service.GetOwnedWeaponsByClassIdsAsync(playerId, dto.ClassIds);
        return Ok(result);
    }

    // POST /api/playerprofile/onboarding/complete (and /api/player/onboarding/complete)
    [HttpPost("onboarding/complete")]
    [HttpPost("/api/player/onboarding/complete")]
    public async Task<ActionResult> CompleteOnboarding()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var updated = await _service.SetOnboardingStageAsync(playerId, "Completed");
        if (!updated) return NotFound("Profile not found.");

        return Ok(new { onboardingStage = "Completed" });
    }
}
