using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

public static class GameEventKeys
{
    public const string Login7Days = "login_7_days";
    public const string X2FirstTopUp = "x2_first_topup";
    public const string AscensionRewards = "ascension_rewards";
    public const string VisitWebsite = "visit_website";
}

[BsonIgnoreExtraElements]
public class AscensionMilestoneConfig
{
    public int RequiredLevel { get; set; }
    public int RewardGems { get; set; }
}

[BsonIgnoreExtraElements]
public class GameEventConfig
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string EventKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// "timed" (has StartAtUtc/EndAtUtc & CycleNumber, Admin can re-activate)
    /// or "one_time" (ends per-player once all rewards are claimed).
    /// </summary>
    public string EventType { get; set; } = "one_time";

    public bool IsEnabled { get; set; } = true;
    public int DefaultDurationDays { get; set; } = 0;
    public DateTime? StartAtUtc { get; set; }
    public DateTime? EndAtUtc { get; set; }

    /// <summary>
    /// Increments each time Admin re-activates a timed event so player progress resets cleanly for the new cycle.
    /// </summary>
    public int CycleNumber { get; set; } = 1;

    public List<int> LoginDayRewards { get; set; } = [];
    public List<AscensionMilestoneConfig> AscensionMilestones { get; set; } = [];
    public int VisitRewardGems { get; set; } = 1000;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[BsonIgnoreExtraElements]
public class PlayerEventProgress
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string PlayerId { get; set; } = string.Empty;

    // 1. Login 7 Days (real-time calendar dates in UTC+7, e.g. "2026-12-01")
    public int LoginCycleNumber { get; set; } = 1;
    public List<string> LoginDateKeys { get; set; } = [];
    public List<int> ClaimedLoginDays { get; set; } = [];

    // 2. X2 First Top Up (per-pack first purchase; resets when X2TopUpCycleNumber != config.CycleNumber)
    public int X2TopUpCycleNumber { get; set; } = 1;
    public bool X2FirstTopUpUsed { get; set; } = false;
    public DateTime? X2FirstTopUpUsedAt { get; set; }
    public List<string> X2UsedPackIds { get; set; } = [];

    // 3. Ascension Rewards (one-time per account; ends once all milestones are claimed)
    public List<int> ClaimedAscensionLevels { get; set; } = [];
    public bool AscensionCompleted { get; set; } = false;

    // 4. Visit Official Website (one-time per account; ends once Go + Claim are completed)
    public bool WebsiteVisited { get; set; } = false;
    public bool WebsiteRewardClaimed { get; set; } = false;
    public DateTime? WebsiteCompletedAt { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
