using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

public class TechnicalDiagnosticEvent
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    // LOGIN_ERROR | MATCHMAKING_ERROR | PAYMENT_ERROR | SYSTEM_ERROR
    public string Category { get; set; } = "SYSTEM_ERROR";

    // WARN | ERROR | CRITICAL
    public string Severity { get; set; } = "ERROR";

    public string Source { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? PlayerId { get; set; }
    public string? Username { get; set; }
    public string? MatchId { get; set; }
    public long? OrderCode { get; set; }
    public string? RequestPath { get; set; }
    public int? StatusCode { get; set; }
    public string? IpAddress { get; set; }
    public string? Details { get; set; }
}
