using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GameInventoryApi.Models;

[BsonIgnoreExtraElements]
public class PlayerProfile
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string PlayerId { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public int Level { get; set; } = 1;
    public int Experience { get; set; } = 0;

    [BsonIgnore]
    public int MaxExperience => PlayerLevelProgression.GetRequiredExpForNextLevel(Level);

    [BsonIgnore]
    public int MaxLevel => PlayerLevelProgression.MaxLevel;

    [BsonIgnore]
    public bool IsMaxLevel => Level >= PlayerLevelProgression.MaxLevel;
    public int Gold { get; set; } = 0;
    public int Gems { get; set; } = 0;
    /// <summary>Maintenance reward notification IDs atomically claimed by this player.</summary>
    public List<string> ClaimedMaintenanceNotificationIds { get; set; } = new();
    public int Rating { get; set; } = 0;
    public int RankTier { get; set; } = 0;
    public int RankWins { get; set; } = 0;
    public int RankLosses { get; set; } = 0;
    public int AvatarId { get; set; } = 0;
    public string Signature { get; set; } = string.Empty;

    /// <summary>The unit the player chose to stand for them in large pictures. 0 = not chosen.</summary>
    public int RepresentativeUnitId { get; set; } = 0;

    /// <summary>The unit to show: the chosen one while it is owned, otherwise the first owned one, 0 without any.</summary>
    [BsonIgnore]
    public int ShownUnitId => OwnedUnits.Any(u => u.UnitDefinitionUId == RepresentativeUnitId)
        ? RepresentativeUnitId
        : OwnedUnits.FirstOrDefault()?.UnitDefinitionUId ?? 0;

    public DateTime LastLogin { get; set; } = DateTime.UtcNow;

    public bool IsBanned { get; set; } = false;
    public string? BanReason { get; set; }
    public DateTime? BannedAt { get; set; }
    public string? BanDuration { get; set; }

    public List<OwnedUnit> OwnedUnits { get; set; } = new();
    public List<OwnedWeapon> OwnedWeapons { get; set; } = new();
    public List<OwnedTrinket> OwnedTrinkets { get; set; } = new();
    public Dictionary<string, GachaPityState> GachaPityByBanner { get; set; } = new();

    // Post-Chapter 0 guided meta-tutorial state:
    // "PendingChapter0" | "NeedGacha" | "NeedUnitConfig" | "Completed"
    // Defaults to "Completed" so existing accounts remain unlocked.
    public string OnboardingStage { get; set; } = "Completed";

    // One-time flag ensuring the 1,600 Starter Gems for the Chapter 0 Gacha tutorial are granted at most once.
    public bool TutorialGachaGemsGranted { get; set; } = false;
}

[BsonIgnoreExtraElements]
public class GachaPityState
{
    public int PullsSinceRare { get; set; }
    public bool GuaranteedFeatured { get; set; }
}

[BsonIgnoreExtraElements]
public class OwnedUnit
{
    public string OwnedUnitId { get; set; } = string.Empty;
    public int UnitDefinitionUId { get; set; }
    public int Grade { get; set; } = 1;
    public List<int> UnlockedClassIds { get; set; } = new();
    public int EquippedMovementSkillId { get; set; } = -1;
    public string EquippedOwnedWeaponId { get; set; } = string.Empty;
    public string EquippedOwnedTrinketId { get; set; } = string.Empty;
    public int EquippedClassSkillId { get; set; } = -1;
}

[BsonIgnoreExtraElements]
public class OwnedWeapon
{
    public string OwnedWeaponId { get; set; } = string.Empty;
    public int WeaponDefinitionId { get; set; }
}

[BsonIgnoreExtraElements]
public class OwnedTrinket
{
    public string OwnedTrinketId { get; set; } = string.Empty;
    public int TrinketDefinitionId { get; set; }
}
