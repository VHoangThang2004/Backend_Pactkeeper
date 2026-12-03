using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

public static class SupportTicketStatus
{
    public const string Open = "OPEN";
    public const string InProgress = "IN_PROGRESS";
    public const string WaitingRating = "WAITING_RATING";
    public const string Resolved = "RESOLVED";

    public static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        Open,
        InProgress,
        WaitingRating,
        Resolved
    };
}

public static class SupportTicketCategory
{
    public const string Bug = "BUG";
    public const string ReportPlayer = "REPORT_PLAYER";
    public const string AccountAppeal = "ACCOUNT_APPEAL";
    public const string Payment = "PAYMENT";
    public const string Feedback = "FEEDBACK";

    public static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        Bug,
        ReportPlayer,
        AccountAppeal,
        Payment,
        Feedback
    };
}

public class SupportTicket
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string TicketCode { get; set; } = string.Empty;
    public string PlayerId { get; set; } = string.Empty;
    public string PlayerName { get; set; } = string.Empty;

    public string Category { get; set; } = SupportTicketCategory.Feedback;
    public string SubCategory { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string TargetReference { get; set; } = string.Empty;
    public string ClientVersion { get; set; } = string.Empty;
    public string AttachmentUrl { get; set; } = string.Empty;

    public string Status { get; set; } = SupportTicketStatus.Open;
    public string AdminResponse { get; set; } = string.Empty;
    public string HandledBy { get; set; } = string.Empty;

    public int? Rating { get; set; }
    public string RatingComment { get; set; } = string.Empty;
    public DateTime? RatedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }
}
