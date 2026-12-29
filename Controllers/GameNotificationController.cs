using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/game-notification")]
[Authorize]
public class GameNotificationController(
    IGameNotificationService gameNotificationService,
    IRolePermissionCache permissionCache,
    IRewardProgressService rewardProgressService) : ControllerBase
{
    private readonly IGameNotificationService _gameNotificationService = gameNotificationService;
    private readonly IRolePermissionCache _permissionCache = permissionCache;

    private string? GetPlayerId() =>
        User.FindFirst("PlayerId")?.Value
        ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? User.FindFirst("sub")?.Value;

    // GET /api/game-notification
    [HttpGet]
    [Authorize(Roles = "Player,Admin")]
    public async Task<ActionResult<List<GameNotificationDto>>> GetNotifications()
    {
        var playerId = GetPlayerId();
        if (playerId == null) return Unauthorized(new { message = "No PlayerId claim found in token. Please log in as a Player and authorize in Swagger." });

        await rewardProgressService.RollOverAsync(playerId); // may send yesterday's unclaimed quest rewards
        var list = await _gameNotificationService.GetPlayerGameNotificationsAsync(playerId);
        var result = list.Select(n =>
        {
            var isRead = n.PlayerId == playerId ? n.Read : n.ReadByPlayerIds?.Contains(playerId) == true;
            return new GameNotificationDto(
                n.Id,
                n.Type,
                n.Title,
                n.Message,
                isRead,
                isRead,
                n.CreatedAt,
                n.RewardGems,
                n.RewardGems > 0,
                n.IsClaimed
            );
        }).ToList();

        return Ok(result);
    }

    // POST /api/game-notification/{id}/read
    [HttpPost("{id}/read")]
    public async Task<IActionResult> MarkAsRead(string id)
    {
        var playerId = GetPlayerId();
        if (playerId == null) return Unauthorized(new { message = "No PlayerId claim found in token." });

        var success = await _gameNotificationService.MarkAsReadAsync(playerId, id);
        if (!success) return NotFound();

        return Ok();
    }

    // POST /api/game-notification/read-all
    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllAsRead()
    {
        var playerId = GetPlayerId();
        if (playerId == null) return Unauthorized(new { message = "No PlayerId claim found in token." });

        await _gameNotificationService.MarkAllAsReadAsync(playerId);
        return Ok();
    }

    // POST /api/game-notification/{id}/claim
    [HttpPost("{id}/claim")]
    [Authorize(Roles = "Player")]
    public async Task<IActionResult> ClaimMaintenanceReward(string id)
    {
        var playerId = GetPlayerId();
        if (playerId == null) return Unauthorized(new { message = "No PlayerId claim found in token." });

        var result = await _gameNotificationService.ClaimMaintenanceRewardAsync(playerId, id);
        if (!result.Success)
            return NotFound(new { message = result.Message });

        return Ok(result);
    }

    // DELETE /api/game-notification/{id}
    [HttpDelete("{id}")]
    [Authorize(Roles = "Player")]
    public async Task<IActionResult> Delete(string id)
    {
        var playerId = GetPlayerId();
        if (playerId == null) return Unauthorized(new { message = "No PlayerId claim found in token." });

        var error = await _gameNotificationService.DeleteAsync(playerId, id);
        return error == null ? NoContent() : BadRequest(new { message = error });
    }

    // DELETE /api/game-notification/read — every read mail; unclaimed rewards stay
    [HttpDelete("read")]
    [Authorize(Roles = "Player")]
    public async Task<IActionResult> DeleteRead()
    {
        var playerId = GetPlayerId();
        if (playerId == null) return Unauthorized(new { message = "No PlayerId claim found in token." });

        return Ok(new { deleted = await _gameNotificationService.DeleteReadAsync(playerId) });
    }

    // POST /api/game-notification (Admin broadcast or targeted player moderation warning)
    [HttpPost]
    [RequirePermission("players.ban", "treasury.adjust")]
    public async Task<ActionResult<GameNotificationDto>> CreateNotification([FromBody] CreateGameNotificationRequestDto dto)
    {
        // Global broadcast (no specific PlayerId) requires both moderation and player-edit permissions
        if (string.IsNullOrWhiteSpace(dto.PlayerId))
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? User.FindFirst("sub")?.Value;
            var roleClaim = User.FindFirst(ClaimTypes.Role)?.Value;
            var perms = await _permissionCache.GetEffectivePermissionsAsync(userId, roleClaim);
            if (!perms.Contains("players.ban") || !perms.Contains("treasury.adjust"))
            {
                return Forbid();
            }
        }

        var notif = await _gameNotificationService.CreateGameNotificationAsync(
            dto.PlayerId,
            dto.Type,
            dto.Title,
            dto.Message,
            dto.ExpiresAt
        );

        return Ok(new GameNotificationDto(
            notif.Id,
            notif.Type,
            notif.Title,
            notif.Message,
            notif.Read,
            notif.Read,
            notif.CreatedAt,
            notif.RewardGems,
            notif.RewardGems > 0,
            notif.IsClaimed
        ));
    }
}

public record GameNotificationDto(
    string Id,
    string Type,
    string Title,
    string Message,
    bool Read,
    bool IsRead,
    DateTime CreatedAt,
    int RewardGems,
    bool IsClaimable,
    bool IsClaimed
);

public class CreateGameNotificationRequestDto
{
    public string? PlayerId { get; set; }
    public string Type { get; set; } = "System";
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    [JsonConverter(typeof(FlexibleNullableDateTimeConverter))]
    public DateTime? ExpiresAt { get; set; }
}

/// <summary>
/// Parses nullable UTC timestamps flexibly (treats blank strings as null, accepts space separators
/// and offsets without colons) and emits an actionable error message on invalid calendar dates.
/// </summary>
public sealed class FlexibleNullableDateTimeConverter : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("expiresAt must be an ISO-8601 date/time string or null.");

        var raw = reader.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (DateTimeOffset.TryParse(
                raw.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed.UtcDateTime;
        }

        throw new JsonException(
            $"Invalid expiresAt value '{raw}'. Use a valid ISO-8601 date/time (e.g. '2026-12-01T12:00:00Z') or null.");
    }

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
            writer.WriteStringValue(value.Value);
        else
            writer.WriteNullValue();
    }
}
