using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

public class RewardProgress
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string PlayerId { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public int CurrentCount { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime? CompletedAt { get; set; }
    public bool IsReceived { get; set; }
    public DateTime? ReceivedAt { get; set; }

    /// <summary>Daily / weekly quests: start of the day or week this progress belongs to.</summary>
    public DateTime? CycleStart { get; set; }
}
