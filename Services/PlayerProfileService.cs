using System.Linq.Expressions;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

public class PlayerProfileService : IPlayerProfileService
{
    private readonly IMongoRepository<PlayerProfile> _repository;
    private readonly IMongoRepository<UnitDefinition> _unitRepository;
    private readonly IMongoRepository<WeaponDefinition> _weaponRepository;
    private readonly IMongoRepository<TrinketDefinition> _trinketRepository;
    private readonly IMongoRepository<ClassDefinition> _classRepository;

    public PlayerProfileService(
        IMongoRepository<PlayerProfile> repository,
        IMongoRepository<UnitDefinition> unitRepository,
        IMongoRepository<WeaponDefinition> weaponRepository,
        IMongoRepository<TrinketDefinition> trinketRepository,
        IMongoRepository<ClassDefinition> classRepository)
    {
        _repository = repository;
        _unitRepository = unitRepository;
        _weaponRepository = weaponRepository;
        _trinketRepository = trinketRepository;
        _classRepository = classRepository;
    }

    public Task<PlayerProfile?> GetByFilterAsync(Expression<Func<PlayerProfile, bool>> filter)
        => _repository.GetByFilterAsync(filter);

    public Task UpdateAsync(string id, PlayerProfile profile)
        => _repository.UpdateAsync(id, profile);

    public Task CreateAsync(string playerId, PlayerProfile profile)
        => _repository.CreateAsync(profile);

    public async Task CreateInitialProfileAsync(string playerId, string username)
    {
        var starterUnits = await _unitRepository.GetAllByFilterAsync(u => u.GivenAtRegister);
        var starterWeapons = await _weaponRepository.GetAllByFilterAsync(w => w.GivenAtRegister);
        var starterTrinkets = await _trinketRepository.GetAllByFilterAsync(t => t.GivenAtRegister);

        var ownedWeapons = starterWeapons.Select(w => new OwnedWeapon
        {
            OwnedWeaponId = Guid.NewGuid().ToString(),
            WeaponDefinitionId = w.WeaponId,
        }).ToList();

        var weaponDefByClass = starterWeapons
            .GroupBy(w => w.ClassId)
            .ToDictionary(g => g.Key, g => g.First().WeaponId);

        var profile = new PlayerProfile
        {
            PlayerId = playerId,
            Username = username,
            Gems = 0,
            OnboardingStage = "PendingChapter0",
            TutorialGachaGemsGranted = false,
            OwnedUnits = starterUnits.Select(u =>
            {
                int primaryClass = u.ClassIds.FirstOrDefault();
                string defaultOwnedWeaponId = string.Empty;
                if (primaryClass > 0 && weaponDefByClass.TryGetValue(primaryClass, out int wDefId))
                {
                    defaultOwnedWeaponId = ownedWeapons.FirstOrDefault(ow => ow.WeaponDefinitionId == wDefId)?.OwnedWeaponId ?? string.Empty;
                }

                return new OwnedUnit
                {
                    OwnedUnitId = Guid.NewGuid().ToString(),
                    UnitDefinitionUId = u.UId,
                    Grade = 1,
                    UnlockedClassIds = new List<int>(u.ClassIds),
                    EquippedMovementSkillId = primaryClass > 0 ? 1000 + primaryClass : -1,
                    EquippedOwnedWeaponId = defaultOwnedWeaponId,
                    EquippedOwnedTrinketId = string.Empty,
                    EquippedClassSkillId = primaryClass > 0 ? 3000 + primaryClass : -1,
                };
            }).ToList(),
            OwnedWeapons = ownedWeapons,
            OwnedTrinkets = starterTrinkets.Select(t => new OwnedTrinket
            {
                OwnedTrinketId = Guid.NewGuid().ToString(),
                TrinketDefinitionId = t.TrinketId,
            }).ToList(),
        };

        await _repository.CreateAsync(profile);
    }
    public async Task<(bool Success, string? Error)> UpdateUnitMovementSkillAsync(
        string playerId, string ownedUnitId, int skillId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return (false, "Profile not found.");

        var unit = profile.OwnedUnits.FirstOrDefault(u => u.OwnedUnitId == ownedUnitId);
        if (unit == null) return (false, "Unit not found.");

        if (skillId != -1)
        {
            var classDef = await _classRepository.GetByFilterAsync(c => c.MovementSkillId == skillId);
            if (classDef == null) return (false, "No class has that movement skill.");
            if (!unit.UnlockedClassIds.Contains(classDef.ClassId))
                return (false, $"Class {classDef.ClassId} is not unlocked for this unit.");
        }

        unit.EquippedMovementSkillId = skillId;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> UpdateUnitClassSkillAsync(
        string playerId, string ownedUnitId, int skillId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return (false, "Profile not found.");

        var unit = profile.OwnedUnits.FirstOrDefault(u => u.OwnedUnitId == ownedUnitId);
        if (unit == null) return (false, "Unit not found.");

        if (skillId != -1)
        {
            var classDef = await _classRepository.GetByFilterAsync(c => c.ClassSkillId == skillId);
            if (classDef == null) return (false, "No class has that class skill.");
            if (!unit.UnlockedClassIds.Contains(classDef.ClassId))
                return (false, $"Class {classDef.ClassId} is not unlocked for this unit.");
        }

        unit.EquippedClassSkillId = skillId;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> UpdateUnitWeaponAsync(
        string playerId, string ownedUnitId, string? ownedWeaponId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return (false, "Profile not found.");

        var unit = profile.OwnedUnits.FirstOrDefault(u => u.OwnedUnitId == ownedUnitId);
        if (unit == null) return (false, "Unit not found.");

        if (string.IsNullOrEmpty(ownedWeaponId))
        {
            unit.EquippedOwnedWeaponId = string.Empty;
            await _repository.UpdateAsync(profile.Id, profile);
            return (true, null);
        }

        var ownedWeapon = profile.OwnedWeapons.FirstOrDefault(w => w.OwnedWeaponId == ownedWeaponId);
        if (ownedWeapon == null) return (false, "Weapon not owned.");

        var weaponDef = await _weaponRepository.GetByFilterAsync(w => w.WeaponId == ownedWeapon.WeaponDefinitionId);
        if (weaponDef == null) return (false, "Weapon definition not found.");

        if (!unit.UnlockedClassIds.Contains(weaponDef.ClassId))
            return (false, $"Class {weaponDef.ClassId} is not unlocked for this unit.");

        foreach (var other in profile.OwnedUnits.Where(u => u.EquippedOwnedWeaponId == ownedWeaponId))
            other.EquippedOwnedWeaponId = string.Empty;

        unit.EquippedOwnedWeaponId = ownedWeaponId;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> UpdateUnitTrinketAsync(
        string playerId, string ownedUnitId, string? ownedTrinketId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return (false, "Profile not found.");

        var unit = profile.OwnedUnits.FirstOrDefault(u => u.OwnedUnitId == ownedUnitId);
        if (unit == null) return (false, "Unit not found.");

        if (string.IsNullOrEmpty(ownedTrinketId))
        {
            unit.EquippedOwnedTrinketId = string.Empty;
            await _repository.UpdateAsync(profile.Id, profile);
            return (true, null);
        }

        var ownedTrinket = profile.OwnedTrinkets.FirstOrDefault(t => t.OwnedTrinketId == ownedTrinketId);
        if (ownedTrinket == null) return (false, "Trinket not owned.");

        var trinketDef = await _trinketRepository.GetByFilterAsync(t => t.TrinketId == ownedTrinket.TrinketDefinitionId);
        if (trinketDef == null) return (false, "Trinket definition not found.");

        // Unequip from any other unit
        foreach (var other in profile.OwnedUnits.Where(u => u.EquippedOwnedTrinketId == ownedTrinketId))
            other.EquippedOwnedTrinketId = string.Empty;

        unit.EquippedOwnedTrinketId = ownedTrinketId;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    public async Task<List<OwnedWeaponResultDto>> GetOwnedWeaponsByClassIdsAsync(
        string playerId, List<int> classIds)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return [];

        var weaponDefs = await _weaponRepository.GetAllByFilterAsync(w => classIds.Contains(w.ClassId));
        var defIdSet = weaponDefs.Select(w => w.WeaponId).ToHashSet();

        var equippedIds = profile.OwnedUnits
            .Select(u => u.EquippedOwnedWeaponId)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet();

        return profile.OwnedWeapons
            .Where(w => defIdSet.Contains(w.WeaponDefinitionId))
            .Select(w => new OwnedWeaponResultDto(
                w.OwnedWeaponId,
                w.WeaponDefinitionId,
                equippedIds.Contains(w.OwnedWeaponId)))
            .ToList();
    }

    public async Task<PlayerLoadoutDataDto?> GetLoadoutDataAsync(string playerId, List<int> uIds)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return null;

        var units = await BuildUnitConfigsAsync(profile, uIds);
        return new PlayerLoadoutDataDto(playerId, units);
    }

    public async Task<List<UnitConfigDto>> GetAllUnitConfigsAsync(string playerId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return [];

        var allUIds = profile.OwnedUnits.Select(u => u.UnitDefinitionUId).ToList();
        return await BuildUnitConfigsAsync(profile, allUIds);
    }
    public async Task<UnitConfigDto?> GetUnitConfigAsync(string playerId, string ownedUnitId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return null;

        var ownedUnit = profile.OwnedUnits.FirstOrDefault(u => u.OwnedUnitId == ownedUnitId);
        if (ownedUnit == null) return null;

        var configs = await BuildUnitConfigsAsync(profile, new List<int> { ownedUnit.UnitDefinitionUId });
        return configs.FirstOrDefault();
    }

    public async Task<List<OwnedWeaponResultDto>> GetAllOwnedWeaponsAsync(string playerId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return [];

        var equippedIds = profile.OwnedUnits
            .Select(u => u.EquippedOwnedWeaponId)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet();

        return profile.OwnedWeapons
            .Select(w => new OwnedWeaponResultDto(
                w.OwnedWeaponId,
                w.WeaponDefinitionId,
                equippedIds.Contains(w.OwnedWeaponId)))
            .ToList();
    }

    public async Task<List<OwnedTrinketResultDto>> GetAllOwnedTrinketsAsync(string playerId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return [];

        var equippedIds = profile.OwnedUnits
            .Select(u => u.EquippedOwnedTrinketId)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet();

        return profile.OwnedTrinkets
            .Select(t => new OwnedTrinketResultDto(
                t.OwnedTrinketId,
                t.TrinketDefinitionId,
                equippedIds.Contains(t.OwnedTrinketId)))
            .ToList();
    }
    /// <summary>
    /// Credits purchased (plus any X2 bonus) gems to the player's MongoDB profile.
    /// </summary>
    public async Task AddGemsAsync(string playerId, int gems)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return;
        profile.Gems += gems;
        await _repository.UpdateAsync(profile.Id, profile);
    }

    public async Task<(int ExpAdded, int OldLevel, int NewLevel, int CurrentExp)> AddExperienceAsync(string playerId, int expAmount)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return (0, 1, 1, 0);

        var result = PlayerLevelProgression.ApplyExperience(profile, expAmount);
        await _repository.UpdateAsync(profile.Id, profile);
        return result;
    }

    public async Task<(bool Success, string? Error)> SetAvatarAsync(string playerId, int avatarId)
    {
        if (avatarId < 0)
            return (false, "Invalid avatar.");

        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null)
            return (false, "Profile not found.");

        profile.AvatarId = avatarId;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> SetSignatureAsync(string playerId, string? signature)
    {
        var text = (signature ?? string.Empty).Trim();
        if (text.Length > 120)
            text = text.Substring(0, 120);

        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null)
            return (false, "Profile not found.");

        profile.Signature = text;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> SetRepresentativeAsync(string playerId, int unitId)
    {
        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null)
            return (false, "Profile not found.");
        if (profile.OwnedUnits.All(u => u.UnitDefinitionUId != unitId))
            return (false, "You do not own this unit.");

        profile.RepresentativeUnitId = unitId;
        await _repository.UpdateAsync(profile.Id, profile);
        return (true, null);
    }

    private static int GetOnboardingStageOrder(string? stage) => stage switch
    {
        "PendingChapter0" => 0,
        "NeedGacha"       => 1,
        "NeedUnitConfig"  => 2,
        "Completed"       => 3,
        _                 => -1
    };

    public async Task<bool> SetOnboardingStageAsync(string playerId, string stage)
    {
        int targetOrder = GetOnboardingStageOrder(stage);
        if (targetOrder < 0) return false;

        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return false;

        int currentOrder = GetOnboardingStageOrder(profile.OnboardingStage);
        // Never move OnboardingStage backward once it has progressed forward.
        if (currentOrder >= targetOrder)
        {
            if (targetOrder >= 2 && !profile.TutorialGachaGemsGranted)
            {
                profile.TutorialGachaGemsGranted = true;
                await _repository.UpdateAsync(profile.Id, profile);
            }
            return true;
        }

        profile.OnboardingStage = stage;
        if (targetOrder >= 2)
            profile.TutorialGachaGemsGranted = true;

        await _repository.UpdateAsync(profile.Id, profile);
        return true;
    }

    public async Task<bool> TryGrantTutorialGachaGemsOnceAsync(string playerId, int gemsAmount)
    {
        if (gemsAmount <= 0) return false;

        // Atomic one-time grant: matches only if TutorialGachaGemsGranted is not true
        // AND OnboardingStage has NOT moved forward to NeedUnitConfig / Completed.
        var update = Builders<PlayerProfile>.Update
            .Inc(p => p.Gems, gemsAmount)
            .Set(p => p.TutorialGachaGemsGranted, true)
            .Set(p => p.OnboardingStage, "NeedGacha");

        var matched = await _repository.FindOneAndUpdateAsync(
            p => p.PlayerId == playerId
                 && p.TutorialGachaGemsGranted != true
                 && (p.OnboardingStage == "PendingChapter0"
                     || p.OnboardingStage == "NeedGacha"
                     || p.OnboardingStage == ""),
            update);

        return matched != null;
    }

    /// <summary>
    /// Grants bundled units, weapons, and trinkets from a confirmed TopUpPack purchase,
    /// generating a fresh Owned* GUID for each granted item.
    /// </summary>
    public async Task GrantItemsAsync(string playerId, List<int> unitDefIds, List<int> weaponDefIds, List<int> trinketDefIds)
    {
        if (unitDefIds.Count == 0 && weaponDefIds.Count == 0 && trinketDefIds.Count == 0) return;

        var profile = await _repository.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null) return;

        if (unitDefIds.Count > 0)
        {
            var unitDefs = await _unitRepository.GetAllByFilterAsync(u => unitDefIds.Contains(u.UId));
            var defMap = unitDefs.ToDictionary(u => u.UId);
            foreach (var defId in unitDefIds)
            {
                if (!defMap.TryGetValue(defId, out var def)) continue;
                profile.OwnedUnits.Add(new OwnedUnit
                {
                    OwnedUnitId = Guid.NewGuid().ToString(),
                    UnitDefinitionUId = defId,
                    Grade = 1,
                    UnlockedClassIds = [.. def.ClassIds],
                    EquippedMovementSkillId = -1,
                    EquippedOwnedWeaponId = string.Empty,
                    EquippedOwnedTrinketId = string.Empty,
                    EquippedClassSkillId = -1,
                });
            }
        }

        foreach (var defId in weaponDefIds)
            ApplyReward(profile, new Reward { Type = RewardType.Weapon, DefinitionId = defId });

        foreach (var defId in trinketDefIds)
            ApplyReward(profile, new Reward { Type = RewardType.Trinket, DefinitionId = defId });

        await _repository.UpdateAsync(profile.Id, profile);
    }

    public const int MaxWeaponCopies = 5;
    public const int MaxTrinketCopies = 5;

    // Gems awarded instead of a duplicate item, by tier
    private static int DuplicateCompensation(int tier) => tier switch
    {
        1 => 30,
        2 => 80,
        3 => 150,
        _ => 30
    };

    // Applies a single Reward to an already-loaded profile (mutates in place, caller persists).
    // rewardTier drives duplicate-compensation gem amounts (see DuplicateCompensation); callers
    // outside gacha context (e.g. mission/quest rewards) can leave it at the default.
    // Core reward & duplicate-handling entry point: credits gems, adds new equipment/units,
    // unlocks new classes on existing units, or converts duplicates into compensation gems.
    public static (bool IsDuplicate, int CompensationGems) ApplyReward(PlayerProfile profile, Reward reward, int rewardTier = 1)
    {
        switch (reward.Type)
        {
            case RewardType.Gems:
                profile.Gems += reward.Amount;
                return (false, 0);

            case RewardType.Weapon:
                int existingWeaponCount = profile.OwnedWeapons.Count(w => w.WeaponDefinitionId == reward.DefinitionId);
                if (existingWeaponCount >= MaxWeaponCopies)
                {
                    int comp = DuplicateCompensation(rewardTier);
                    profile.Gems += comp;
                    return (true, comp);
                }
                profile.OwnedWeapons.Add(new OwnedWeapon
                {
                    OwnedWeaponId = Guid.NewGuid().ToString(),
                    WeaponDefinitionId = reward.DefinitionId,
                });
                return (existingWeaponCount > 0, 0);

            case RewardType.Trinket:
                int existingTrinketCount = profile.OwnedTrinkets.Count(t => t.TrinketDefinitionId == reward.DefinitionId);
                if (existingTrinketCount >= MaxTrinketCopies)
                {
                    int comp = DuplicateCompensation(rewardTier);
                    profile.Gems += comp;
                    return (true, comp);
                }
                profile.OwnedTrinkets.Add(new OwnedTrinket
                {
                    OwnedTrinketId = Guid.NewGuid().ToString(),
                    TrinketDefinitionId = reward.DefinitionId,
                });
                return (existingTrinketCount > 0, 0);

            case RewardType.Unit:
                var owned = profile.OwnedUnits.FirstOrDefault(u => u.UnitDefinitionUId == reward.DefinitionId);
                if (owned != null)
                {
                    if (owned.UnlockedClassIds.Contains(reward.ClassId))
                    {
                        // Class already unlocked — duplicate
                        int comp = DuplicateCompensation(rewardTier);
                        profile.Gems += comp;
                        return (true, comp);
                    }
                    // Unit owned but class not yet unlocked
                    owned.UnlockedClassIds.Add(reward.ClassId);
                    return (false, 0);
                }
                // Brand new unit — pre-equip its class movement & class skill so it is immediately playable
                profile.OwnedUnits.Add(new OwnedUnit
                {
                    OwnedUnitId = Guid.NewGuid().ToString(),
                    UnitDefinitionUId = reward.DefinitionId,
                    Grade = 1,
                    UnlockedClassIds = [reward.ClassId],
                    EquippedMovementSkillId = reward.ClassId > 0 ? 1000 + reward.ClassId : -1,
                    EquippedOwnedWeaponId = string.Empty,
                    EquippedOwnedTrinketId = string.Empty,
                    EquippedClassSkillId = reward.ClassId > 0 ? 3000 + reward.ClassId : -1,
                });
                return (false, 0);

            default:
                return (false, 0);
        }
    }

    private async Task<List<UnitConfigDto>> BuildUnitConfigsAsync(PlayerProfile profile, List<int> uIds)
    {
        var unitDefs = await _unitRepository.GetAllByFilterAsync(u => uIds.Contains(u.UId));
        var unitDefMap = unitDefs.ToDictionary(u => u.UId);

        var weaponDefIds = profile.OwnedWeapons.Select(w => w.WeaponDefinitionId).ToList();
        var weaponDefs = await _weaponRepository.GetAllByFilterAsync(w => weaponDefIds.Contains(w.WeaponId));
        var weaponDefMap = weaponDefs.ToDictionary(w => w.WeaponId);

        var trinketDefIds = profile.OwnedTrinkets.Select(t => t.TrinketDefinitionId).ToList();
        var trinketDefs = trinketDefIds.Count > 0
            ? await _trinketRepository.GetAllByFilterAsync(t => trinketDefIds.Contains(t.TrinketId))
            : [];
        var trinketDefMap = trinketDefs.ToDictionary(t => t.TrinketId);

        var ownedWeaponMap = profile.OwnedWeapons.ToDictionary(w => w.OwnedWeaponId);
        var ownedTrinketMap = profile.OwnedTrinkets.ToDictionary(t => t.OwnedTrinketId);

        var result = new List<UnitConfigDto>();

        foreach (var uId in uIds)
        {
            var ownedUnit = profile.OwnedUnits.FirstOrDefault(u => u.UnitDefinitionUId == uId);
            if (ownedUnit == null) continue;

            if (!unitDefMap.TryGetValue(uId, out var unitDef)) continue;

            var gradeStats = unitDef.StatsByGrade.FirstOrDefault(g => g.Grade == ownedUnit.Grade)
                          ?? unitDef.StatsByGrade.LastOrDefault();
            if (gradeStats == null) continue;

            EquippedEquipmentDataDto? weaponData = null;
            if (!string.IsNullOrEmpty(ownedUnit.EquippedOwnedWeaponId)
                && ownedWeaponMap.TryGetValue(ownedUnit.EquippedOwnedWeaponId, out var ownedWeapon)
                && weaponDefMap.TryGetValue(ownedWeapon.WeaponDefinitionId, out var weaponDef))
            {
                weaponData = new EquippedEquipmentDataDto(
                    weaponDef.WeaponId, weaponDef.SkillId,
                    weaponDef.StatModifiers.MaxHP, weaponDef.StatModifiers.MaxSkillPoint,
                    weaponDef.StatModifiers.Speed, weaponDef.StatModifiers.DamageMultiplier,
                    weaponDef.StatModifiers.DamageReduction);
            }

            EquippedEquipmentDataDto? trinketData = null;
            if (!string.IsNullOrEmpty(ownedUnit.EquippedOwnedTrinketId)
                && ownedTrinketMap.TryGetValue(ownedUnit.EquippedOwnedTrinketId, out var ownedTrinket)
                && trinketDefMap.TryGetValue(ownedTrinket.TrinketDefinitionId, out var trinketDef))
            {
                trinketData = new EquippedEquipmentDataDto(
                    trinketDef.TrinketId, trinketDef.SkillId,
                    trinketDef.StatModifiers.MaxHP, trinketDef.StatModifiers.MaxSkillPoint,
                    trinketDef.StatModifiers.Speed, trinketDef.StatModifiers.DamageMultiplier,
                    trinketDef.StatModifiers.DamageReduction);
            }

            result.Add(new UnitConfigDto(
                OwnedUnitId: ownedUnit.OwnedUnitId,
                UId: uId,
                UnitName: unitDef.UnitName,
                Grade: ownedUnit.Grade,
                PassiveSkillId: unitDef.PassiveSkillId,
                EquippedMovementSkillId: ownedUnit.EquippedMovementSkillId,
                EquippedClassSkillId: ownedUnit.EquippedClassSkillId,
                GradeStats: new UnitGradeStatsDto(
                    gradeStats.MaxHP, gradeStats.MaxSkillPoint, gradeStats.Speed,
                    gradeStats.DamageMultiplier, gradeStats.DamageReduction),
                EquippedWeapon: weaponData,
                EquippedTrinket: trinketData));
        }

        return result;
    }
}
