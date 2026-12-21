using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

/// <summary>
/// Staged balance patch draft (Flow 5 Stage 3).
/// Admin edits are staged here instead of mutating live Unit/Weapon/Trinket definitions directly.
/// Applied atomically only during an active maintenance window (Flow 5 Stage 6).
/// </summary>
[BsonIgnoreExtraElements]
public class BalancePatchDraft
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Base game version this draft was created from (e.g. "0.912").
    /// </summary>
    public string BaseVersion { get; set; } = string.Empty;

    /// <summary>
    /// Proposed target version (e.g. "0.913"). Optional until publish.
    /// </summary>
    public string TargetVersion { get; set; } = string.Empty;

    /// <summary>
    /// Lifecycle status: "DRAFT" | "APPLIED" | "DISCARDED"
    /// </summary>
    public string Status { get; set; } = "DRAFT";

    public string Summary { get; set; } = string.Empty;

    public List<BalanceDraftItem> Items { get; set; } = [];

    public string CreatedBy { get; set; } = "Admin";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string UpdatedBy { get; set; } = "Admin";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? AppliedAtUtc { get; set; }
    public string? AppliedBy { get; set; }
    public string? MaintenanceCycleId { get; set; }
}

[BsonIgnoreExtraElements]
public class BalanceDraftItem
{
    public string ItemId { get; set; } = Guid.NewGuid().ToString("N")[..12];

    /// <summary>
    /// Entity type: "UNIT" | "WEAPON" | "TRINKET"
    /// </summary>
    public string EntityType { get; set; } = "UNIT";

    /// <summary>
    /// Numeric definition identifier (UnitDefinition.UId, WeaponDefinition.WeaponId, TrinketDefinition.TrinketId).
    /// </summary>
    public int EntityId { get; set; }

    public string EntityName { get; set; } = string.Empty;

    /// <summary>
    /// Grade index for UNIT (1..5). Null for WEAPON / TRINKET.
    /// </summary>
    public int? Grade { get; set; }

    public BalanceStatSnapshot CurrentStats { get; set; } = new();
    public BalanceStatSnapshot ProposedStats { get; set; } = new();

    /// <summary>
    /// Strategic priority tier (Flow 5 Stage 3):
    /// "TEMPO_SPEED_SP" (Tier 1 - preferred: Speed / MaxSkillPoint) |
    /// "SCALING_DMG" (Tier 2: DamageMultiplier / DamageReduction) |
    /// "HIGH_RISK_HP" (Tier 3 - requires explicit fairness rationale: MaxHP modified)
    /// </summary>
    public string StrategyTier { get; set; } = "TEMPO_SPEED_SP";

    /// <summary>
    /// True when MaxHP was altered, surfacing a fairness guardrail warning for paying players.
    /// </summary>
    public bool ModifiesHp { get; set; }

    public string FairnessWarning { get; set; } = string.Empty;
    public string Rationale { get; set; } = string.Empty;
    public string UpdatedBy { get; set; } = "Admin";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

[BsonIgnoreExtraElements]
public class BalanceStatSnapshot
{
    public int MaxHP { get; set; }
    public int Speed { get; set; }
    public int MaxSkillPoint { get; set; }
    public int DamageMultiplier { get; set; }
    public int DamageReduction { get; set; }
}
