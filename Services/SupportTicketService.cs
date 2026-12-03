using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using System.Security.Cryptography;

namespace GameInventoryApi.Services;

public class SupportTicketService(IMongoRepository<SupportTicket> repository) : ISupportTicketService
{
    private readonly IMongoRepository<SupportTicket> _repository = repository;

    private static string GenerateTicketCode()
    {
        var datePart = DateTime.UtcNow.ToString("yyMMdd");
        var randomBytes = RandomNumberGenerator.GetBytes(2);
        var suffix = Convert.ToHexString(randomBytes);
        return $"PKT-{datePart}-{suffix}";
    }

    public async Task<SupportTicket> CreateTicketAsync(CreateSupportTicketInput input)
    {
        var normalizedCategory = SupportTicketCategory.Allowed.Contains(input.Category)
            ? input.Category.Trim().ToUpperInvariant()
            : SupportTicketCategory.Feedback;

        var now = DateTime.UtcNow;
        var ticket = new SupportTicket
        {
            TicketCode = GenerateTicketCode(),
            PlayerId = input.PlayerId,
            PlayerName = string.IsNullOrWhiteSpace(input.PlayerName) ? "Wanderer" : input.PlayerName.Trim(),
            Category = normalizedCategory,
            SubCategory = input.SubCategory.Trim(),
            Subject = input.Subject.Trim(),
            Description = input.Description.Trim(),
            TargetReference = input.TargetReference.Trim(),
            ClientVersion = input.ClientVersion.Trim(),
            AttachmentUrl = input.AttachmentUrl.Trim(),
            Status = SupportTicketStatus.Open,
            CreatedAt = now,
            UpdatedAt = now
        };

        await _repository.CreateAsync(ticket);
        return ticket;
    }

    public async Task<List<SupportTicket>> GetPlayerTicketsAsync(string playerId)
    {
        var list = await _repository.GetAllByFilterAsync(t => t.PlayerId == playerId);
        return list.OrderByDescending(t => t.UpdatedAt).ToList();
    }

    public async Task<List<SupportTicket>> GetAllTicketsAsync(string? status = null, string? category = null)
    {
        var list = await _repository.GetAllAsync();
        IEnumerable<SupportTicket> query = list;

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            var normalizedStatus = status.Trim().ToUpperInvariant();
            query = query.Where(t => string.Equals(t.Status, normalizedStatus, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            var normalizedCategory = category.Trim().ToUpperInvariant();
            query = query.Where(t => string.Equals(t.Category, normalizedCategory, StringComparison.OrdinalIgnoreCase));
        }

        return query.OrderByDescending(t => t.UpdatedAt).ToList();
    }

    public Task<SupportTicket?> GetByIdAsync(string id) => _repository.GetByIdAsync(id);

    public async Task<(SupportTicket? Ticket, string? Error)> UpdateTicketByAdminAsync(
        string id,
        string status,
        string? adminResponse,
        string handledBy)
    {
        var ticket = await _repository.GetByIdAsync(id);
        if (ticket == null)
            return (null, "Ticket not found.");

        var normalizedStatus = (status ?? string.Empty).Trim().ToUpperInvariant();
        if (!SupportTicketStatus.Allowed.Contains(normalizedStatus))
            return (null, "Invalid ticket status.");

        ticket.Status = normalizedStatus;
        if (adminResponse != null)
            ticket.AdminResponse = adminResponse.Trim();

        if (!string.IsNullOrWhiteSpace(handledBy))
            ticket.HandledBy = handledBy.Trim();

        var now = DateTime.UtcNow;
        ticket.UpdatedAt = now;
        if (normalizedStatus is SupportTicketStatus.WaitingRating or SupportTicketStatus.Resolved)
        {
            ticket.ResolvedAt ??= now;
        }

        await _repository.UpdateAsync(ticket.Id, ticket);
        return (ticket, null);
    }

    public async Task<(SupportTicket? Ticket, string? Error)> RateTicketAsync(
        string id,
        string playerId,
        int rating,
        string? ratingComment)
    {
        if (rating < 1 || rating > 5)
            return (null, "Rating must be between 1 and 5.");

        var ticket = await _repository.GetByIdAsync(id);
        if (ticket == null)
            return (null, "Ticket not found.");

        if (!string.Equals(ticket.PlayerId, playerId, StringComparison.Ordinal))
            return (null, "You are not allowed to rate this ticket.");

        if (ticket.Status != SupportTicketStatus.WaitingRating && ticket.Status != SupportTicketStatus.Resolved)
            return (null, "Ticket can only be rated once support has completed processing.");

        var now = DateTime.UtcNow;
        ticket.Rating = rating;
        ticket.RatingComment = (ratingComment ?? string.Empty).Trim();
        ticket.RatedAt = now;
        ticket.Status = SupportTicketStatus.Resolved;
        ticket.ResolvedAt ??= now;
        ticket.UpdatedAt = now;

        await _repository.UpdateAsync(ticket.Id, ticket);
        return (ticket, null);
    }
}
