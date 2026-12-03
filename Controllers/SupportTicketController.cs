using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using System.Security.Claims;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/support/tickets")]
[Authorize]
public class SupportTicketController(
    ISupportTicketService ticketService,
    IPlayerProfileService profileService,
    INotificationService notificationService,
    IHubContext<SupportHub> hubContext) : ControllerBase
{
    private readonly ISupportTicketService _ticketService = ticketService;
    private readonly IPlayerProfileService _profileService = profileService;
    private readonly INotificationService _notificationService = notificationService;
    private readonly IHubContext<SupportHub> _hubContext = hubContext;

    private static SupportTicketDto MapDto(SupportTicket t) => new(
        t.Id,
        t.TicketCode,
        t.PlayerId,
        t.PlayerName,
        t.Category,
        t.SubCategory,
        t.Subject,
        t.Description,
        t.TargetReference,
        t.ClientVersion,
        t.AttachmentUrl,
        t.Status,
        t.AdminResponse,
        t.HandledBy,
        t.Rating,
        t.RatingComment,
        t.RatedAt,
        t.CreatedAt,
        t.UpdatedAt,
        t.ResolvedAt
    );

    // POST /api/support/tickets
    [HttpPost]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<SupportTicketDto>> CreateTicket([FromBody] CreateSupportTicketRequestDto dto)
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrWhiteSpace(playerId)) return Unauthorized();

        if (string.IsNullOrWhiteSpace(dto.Subject) || string.IsNullOrWhiteSpace(dto.Description))
            return BadRequest(new { message = "Subject and description are required." });

        var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        var playerName = profile?.Username ?? User.Identity?.Name ?? "Wanderer";

        var ticket = await _ticketService.CreateTicketAsync(new CreateSupportTicketInput(
            PlayerId: playerId,
            PlayerName: playerName,
            Category: dto.Category ?? SupportTicketCategory.Feedback,
            SubCategory: dto.SubCategory ?? string.Empty,
            Subject: dto.Subject,
            Description: dto.Description,
            TargetReference: dto.TargetReference ?? string.Empty,
            ClientVersion: dto.ClientVersion ?? string.Empty,
            AttachmentUrl: dto.AttachmentUrl ?? string.Empty
        ));

        var resultDto = MapDto(ticket);
        await _hubContext.Clients.Group("Admins").SendAsync("TicketUpdated", resultDto);
        await _hubContext.Clients.Group(playerId).SendAsync("TicketUpdated", resultDto);

        return Ok(resultDto);
    }

    // GET /api/support/tickets/my
    [HttpGet("my")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<PlayerTicketsOverviewDto>> GetMyTickets()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrWhiteSpace(playerId)) return Unauthorized();

        var tickets = await _ticketService.GetPlayerTicketsAsync(playerId);
        var dtos = tickets.Select(MapDto).ToList();

        var openCount = dtos.Count(t => t.Status == SupportTicketStatus.Open);
        var inProgressCount = dtos.Count(t => t.Status == SupportTicketStatus.InProgress);
        var waitingRatingCount = dtos.Count(t => t.Status == SupportTicketStatus.WaitingRating);
        var resolvedCount = dtos.Count(t => t.Status == SupportTicketStatus.Resolved);

        return Ok(new PlayerTicketsOverviewDto(
            ActiveCount: openCount + inProgressCount,
            OpenCount: openCount,
            InProgressCount: inProgressCount,
            WaitingRatingCount: waitingRatingCount,
            ResolvedCount: resolvedCount,
            Tickets: dtos
        ));
    }

    // POST /api/support/tickets/{id}/rate
    [HttpPost("{id}/rate")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<SupportTicketDto>> RateTicket(string id, [FromBody] RateSupportTicketRequestDto dto)
    {
        if (!ObjectId.TryParse(id, out _))
            return BadRequest(new { message = "Invalid ticket ID." });

        var playerId = User.FindFirst("PlayerId")?.Value;
        if (string.IsNullOrWhiteSpace(playerId)) return Unauthorized();

        var (ticket, error) = await _ticketService.RateTicketAsync(id, playerId, dto.Rating, dto.Comment);
        if (ticket == null)
            return BadRequest(new { message = error ?? "Could not rate ticket." });

        var resultDto = MapDto(ticket);
        await _hubContext.Clients.Group("Admins").SendAsync("TicketUpdated", resultDto);
        await _hubContext.Clients.Group(playerId).SendAsync("TicketUpdated", resultDto);

        return Ok(resultDto);
    }

    // GET /api/support/tickets/admin
    [HttpGet("admin")]
    [RequirePermission("support.chat")]
    public async Task<ActionResult<List<SupportTicketDto>>> GetAdminTickets(
        [FromQuery] string? status = null,
        [FromQuery] string? category = null)
    {
        var tickets = await _ticketService.GetAllTicketsAsync(status, category);
        return Ok(tickets.Select(MapDto).ToList());
    }

    // PATCH /api/support/tickets/admin/{id}
    [HttpPatch("admin/{id}")]
    [RequirePermission("support.chat")]
    public async Task<ActionResult<SupportTicketDto>> UpdateTicketAdmin(
        string id,
        [FromBody] AdminUpdateSupportTicketRequestDto dto)
    {
        if (!ObjectId.TryParse(id, out _))
            return BadRequest(new { message = "Invalid ticket ID." });

        var staffName = User.FindFirst(ClaimTypes.Name)?.Value
            ?? User.Identity?.Name
            ?? "Keeper of Records";

        var (ticket, error) = await _ticketService.UpdateTicketByAdminAsync(
            id,
            dto.Status,
            dto.AdminResponse,
            staffName);

        if (ticket == null)
            return BadRequest(new { message = error ?? "Failed to update ticket." });

        var statusLabel = ticket.Status switch
        {
            SupportTicketStatus.InProgress => "is now being investigated by Support.",
            SupportTicketStatus.WaitingRating => "has been answered! Please review the reply and rate our service in Help Center.",
            SupportTicketStatus.Resolved => "has been marked as resolved.",
            _ => "status was updated."
        };

        await _notificationService.CreateNotificationAsync(
            ticket.PlayerId,
            ticket.Status == SupportTicketStatus.WaitingRating ? "success" : "info",
            $"Support Ticket {ticket.TicketCode} Updated",
            $"Your request \"{ticket.Subject}\" {statusLabel}"
        );

        var resultDto = MapDto(ticket);
        await _hubContext.Clients.Group("Admins").SendAsync("TicketUpdated", resultDto);
        await _hubContext.Clients.Group(ticket.PlayerId).SendAsync("TicketUpdated", resultDto);

        return Ok(resultDto);
    }
}

public record CreateSupportTicketRequestDto(
    string? Category,
    string? SubCategory,
    string Subject,
    string Description,
    string? TargetReference,
    string? ClientVersion,
    string? AttachmentUrl
);

public record RateSupportTicketRequestDto(int Rating, string? Comment);

public record AdminUpdateSupportTicketRequestDto(string Status, string? AdminResponse);

public record SupportTicketDto(
    string Id,
    string TicketCode,
    string PlayerId,
    string PlayerName,
    string Category,
    string SubCategory,
    string Subject,
    string Description,
    string TargetReference,
    string ClientVersion,
    string AttachmentUrl,
    string Status,
    string AdminResponse,
    string HandledBy,
    int? Rating,
    string RatingComment,
    DateTime? RatedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? ResolvedAt
);

public record PlayerTicketsOverviewDto(
    int ActiveCount,
    int OpenCount,
    int InProgressCount,
    int WaitingRatingCount,
    int ResolvedCount,
    List<SupportTicketDto> Tickets
);
