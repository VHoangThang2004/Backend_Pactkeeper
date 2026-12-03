using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public record CreateSupportTicketInput(
    string PlayerId,
    string PlayerName,
    string Category,
    string SubCategory,
    string Subject,
    string Description,
    string TargetReference,
    string ClientVersion,
    string AttachmentUrl
);

public interface ISupportTicketService
{
    Task<SupportTicket> CreateTicketAsync(CreateSupportTicketInput input);
    Task<List<SupportTicket>> GetPlayerTicketsAsync(string playerId);
    Task<List<SupportTicket>> GetAllTicketsAsync(string? status = null, string? category = null);
    Task<SupportTicket?> GetByIdAsync(string id);
    Task<(SupportTicket? Ticket, string? Error)> UpdateTicketByAdminAsync(
        string id,
        string status,
        string? adminResponse,
        string handledBy);
    Task<(SupportTicket? Ticket, string? Error)> RateTicketAsync(
        string id,
        string playerId,
        int rating,
        string? ratingComment);
}
