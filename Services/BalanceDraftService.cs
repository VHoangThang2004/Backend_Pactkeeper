using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;

namespace GameInventoryApi.Services;

public class BalanceDraftService : IBalanceDraftService
{
    private readonly IMongoRepository<BalancePatchDraft> _draftRepo;
    private readonly IMongoRepository<UnitDefinition> _unitRepo;
    private readonly IMongoRepository<WeaponDefinition> _weaponRepo;
    private readonly IMongoRepository<TrinketDefinition> _trinketRepo;
    private readonly IGameVersionService _versionService;
    private readonly IMongoRepository<AdminAuditLog> _auditRepo;

    public BalanceDraftService(
        IMongoRepository<BalancePatchDraft> draftRepo,
        IMongoRepository<UnitDefinition> unitRepo,
        IMongoRepository<WeaponDefinition> weaponRepo,
        IMongoRepository<TrinketDefinition> trinketRepo,
        IGameVersionService versionService,
        IMongoRepository<AdminAuditLog> auditRepo)
    {
        _draftRepo = draftRepo;
        _unitRepo = unitRepo;
        _weaponRepo = weaponRepo;
        _trinketRepo = trinketRepo;
        _versionService = versionService;
        _auditRepo = auditRepo;
    }

    public async Task<BalancePatchDraft?> GetActiveDraftAsync()
    {
        var all = await _draftRepo.GetAllAsync();
        return all
            .Where(d => string.Equals(d.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.UpdatedAtUtc)
            .FirstOrDefault();
    }

    public async Task<List<BalancePatchDraft>> GetDraftHistoryAsync()
    {
        var all = await _draftRepo.GetAllAsync();
        return all
            .OrderByDescending(d => d.UpdatedAtUtc)
            .Take(20)
            .ToList();
    }

    public async Task<BalancePatchDraft> UpsertDraftItemAsync(UpsertBalanceDraftItemDto dto, string? adminUsername)
    {
        if (dto == null) throw new ArgumentException("Draft item payload is required.");

        string entityType = (dto.EntityType ?? string.Empty).Trim().ToUpperInvariant();
        if (entityType != "UNIT" && entityType != "WEAPON" && entityType != "TRINKET")
        {
            throw new ArgumentException("EntityType must be UNIT, WEAPON, or TRINKET.");
        }

        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
        var (entityName, currentStats, resolvedGrade) = await ResolveLiveEntityStatsAsync(entityType, dto.EntityId, dto.Grade);

        var proposed = dto.ProposedStats ?? new BalanceStatSnapshot();
        bool hpChanged = proposed.MaxHP != currentStats.MaxHP;
        bool speedOrSpChanged = proposed.Speed != currentStats.Speed || proposed.MaxSkillPoint != currentStats.MaxSkillPoint;
        bool dmgChanged = proposed.DamageMultiplier != currentStats.DamageMultiplier || proposed.DamageReduction != currentStats.DamageReduction;

        if (!hpChanged && !speedOrSpChanged && !dmgChanged)
        {
            throw new InvalidOperationException("No stat changes detected compared to current live definition.");
        }

        string rationale = (dto.Rationale ?? string.Empty).Trim();
        if (hpChanged && string.IsNullOrWhiteSpace(rationale))
        {
            throw new InvalidOperationException("Modifying MaxHP affects core unit/equipment value for paying players. A written balance rationale is required.");
        }

        string strategyTier = hpChanged
            ? "HIGH_RISK_HP"
            : dmgChanged && !speedOrSpChanged
                ? "SCALING_DMG"
                : "TEMPO_SPEED_SP";

        string fairnessWarning = hpChanged
            ? "High-Risk HP Change: Prioritise Speed / SP tuning before altering MaxHP to preserve fairness for players who invested in this unit/item."
            : string.Empty;

        var now = DateTime.UtcNow;
        var activeDraft = await GetActiveDraftAsync();
        if (activeDraft == null)
        {
            var versionCfg = await _versionService.GetVersionConfigAsync();
            activeDraft = new BalancePatchDraft
            {
                BaseVersion = versionCfg.LatestVersion,
                TargetVersion = (dto.TargetVersion ?? string.Empty).Trim(),
                Status = "DRAFT",
                Summary = (dto.Summary ?? string.Empty).Trim(),
                Items = [],
                CreatedBy = actor,
                CreatedAtUtc = now,
                UpdatedBy = actor,
                UpdatedAtUtc = now
            };
            await _draftRepo.CreateAsync(activeDraft);
        }

        var existingItem = activeDraft.Items.FirstOrDefault(i =>
            string.Equals(i.EntityType, entityType, StringComparison.OrdinalIgnoreCase) &&
            i.EntityId == dto.EntityId &&
            i.Grade == resolvedGrade);

        if (existingItem != null)
        {
            existingItem.EntityName = entityName;
            existingItem.CurrentStats = currentStats;
            existingItem.ProposedStats = new BalanceStatSnapshot
            {
                MaxHP = proposed.MaxHP,
                Speed = proposed.Speed,
                MaxSkillPoint = proposed.MaxSkillPoint,
                DamageMultiplier = proposed.DamageMultiplier,
                DamageReduction = proposed.DamageReduction
            };
            existingItem.StrategyTier = strategyTier;
            existingItem.ModifiesHp = hpChanged;
            existingItem.FairnessWarning = fairnessWarning;
            existingItem.Rationale = rationale;
            existingItem.UpdatedBy = actor;
            existingItem.UpdatedAtUtc = now;
        }
        else
        {
            activeDraft.Items.Add(new BalanceDraftItem
            {
                ItemId = Guid.NewGuid().ToString("N")[..12],
                EntityType = entityType,
                EntityId = dto.EntityId,
                EntityName = entityName,
                Grade = resolvedGrade,
                CurrentStats = currentStats,
                ProposedStats = new BalanceStatSnapshot
                {
                    MaxHP = proposed.MaxHP,
                    Speed = proposed.Speed,
                    MaxSkillPoint = proposed.MaxSkillPoint,
                    DamageMultiplier = proposed.DamageMultiplier,
                    DamageReduction = proposed.DamageReduction
                },
                StrategyTier = strategyTier,
                ModifiesHp = hpChanged,
                FairnessWarning = fairnessWarning,
                Rationale = rationale,
                UpdatedBy = actor,
                UpdatedAtUtc = now
            });
        }

        if (!string.IsNullOrWhiteSpace(dto.TargetVersion))
        {
            activeDraft.TargetVersion = dto.TargetVersion.Trim();
        }
        if (!string.IsNullOrWhiteSpace(dto.Summary))
        {
            activeDraft.Summary = dto.Summary.Trim();
        }
        activeDraft.UpdatedBy = actor;
        activeDraft.UpdatedAtUtc = now;

        await _draftRepo.UpdateAsync(activeDraft.Id, activeDraft);

        await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
        {
            Category = "Balance",
            Action = "StageBalanceDraftItem",
            TargetId = activeDraft.Id,
            TargetType = "BalancePatchDraft",
            TargetLabel = $"{entityType} #{dto.EntityId} ({entityName})",
            ActorUsername = actor,
            ActorRole = "Admin",
            Rationale = $"Staged {strategyTier} balance adjustment (not live yet). {rationale}".Trim(),
            Timestamp = now
        });

        return activeDraft;
    }

    public async Task<BalancePatchDraft?> RemoveDraftItemAsync(string draftId, string itemId, string? adminUsername)
    {
        var draft = await _draftRepo.GetByIdAsync(draftId);
        if (draft == null || !string.Equals(draft.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int removed = draft.Items.RemoveAll(i => string.Equals(i.ItemId, itemId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return draft;
        }

        draft.UpdatedBy = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
        draft.UpdatedAtUtc = DateTime.UtcNow;
        await _draftRepo.UpdateAsync(draft.Id, draft);
        return draft;
    }

    public async Task<BalancePatchDraft?> DiscardDraftAsync(string draftId, string? adminUsername)
    {
        var draft = await _draftRepo.GetByIdAsync(draftId);
        if (draft == null || !string.Equals(draft.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
        var now = DateTime.UtcNow;
        draft.Status = "DISCARDED";
        draft.UpdatedBy = actor;
        draft.UpdatedAtUtc = now;
        await _draftRepo.UpdateAsync(draft.Id, draft);

        await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
        {
            Category = "Balance",
            Action = "DiscardBalanceDraft",
            TargetId = draft.Id,
            TargetType = "BalancePatchDraft",
            TargetLabel = $"Draft from v{draft.BaseVersion}",
            ActorUsername = actor,
            ActorRole = "Admin",
            Rationale = $"Discarded staged balance draft with {draft.Items.Count} item(s).",
            Timestamp = now
        });

        return draft;
    }

    public async Task<int> ApplyDraftToLiveDefinitionsAsync(string draftId, string maintenanceCycleId, string? adminUsername)
    {
        var draft = await _draftRepo.GetByIdAsync(draftId);
        if (draft == null || !string.Equals(draft.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
        int appliedCount = 0;

        var units = await _unitRepo.GetAllAsync();
        var weapons = await _weaponRepo.GetAllAsync();
        var trinkets = await _trinketRepo.GetAllAsync();

        foreach (var item in draft.Items)
        {
            if (string.Equals(item.EntityType, "UNIT", StringComparison.OrdinalIgnoreCase))
            {
                var unit = units.FirstOrDefault(u => u.UId == item.EntityId);
                if (unit == null) continue;
                int targetGrade = item.Grade ?? 1;
                var gradeStats = unit.StatsByGrade.FirstOrDefault(g => g.Grade == targetGrade);
                if (gradeStats == null) continue;

                gradeStats.MaxHP = item.ProposedStats.MaxHP;
                gradeStats.Speed = item.ProposedStats.Speed;
                gradeStats.MaxSkillPoint = item.ProposedStats.MaxSkillPoint;
                gradeStats.DamageMultiplier = item.ProposedStats.DamageMultiplier;
                gradeStats.DamageReduction = item.ProposedStats.DamageReduction;
                await _unitRepo.UpdateAsync(unit.Id, unit);
                appliedCount++;
            }
            else if (string.Equals(item.EntityType, "WEAPON", StringComparison.OrdinalIgnoreCase))
            {
                var weapon = weapons.FirstOrDefault(w => w.WeaponId == item.EntityId);
                if (weapon == null) continue;
                weapon.StatModifiers ??= new EquipmentStatModifiers();
                weapon.StatModifiers.MaxHP = item.ProposedStats.MaxHP;
                weapon.StatModifiers.Speed = item.ProposedStats.Speed;
                weapon.StatModifiers.MaxSkillPoint = item.ProposedStats.MaxSkillPoint;
                weapon.StatModifiers.DamageMultiplier = item.ProposedStats.DamageMultiplier;
                weapon.StatModifiers.DamageReduction = item.ProposedStats.DamageReduction;
                await _weaponRepo.UpdateAsync(weapon.Id, weapon);
                appliedCount++;
            }
            else if (string.Equals(item.EntityType, "TRINKET", StringComparison.OrdinalIgnoreCase))
            {
                var trinket = trinkets.FirstOrDefault(t => t.TrinketId == item.EntityId);
                if (trinket == null) continue;
                trinket.StatModifiers ??= new EquipmentStatModifiers();
                trinket.StatModifiers.MaxHP = item.ProposedStats.MaxHP;
                trinket.StatModifiers.Speed = item.ProposedStats.Speed;
                trinket.StatModifiers.MaxSkillPoint = item.ProposedStats.MaxSkillPoint;
                trinket.StatModifiers.DamageMultiplier = item.ProposedStats.DamageMultiplier;
                trinket.StatModifiers.DamageReduction = item.ProposedStats.DamageReduction;
                await _trinketRepo.UpdateAsync(trinket.Id, trinket);
                appliedCount++;
            }
        }

        var now = DateTime.UtcNow;
        draft.Status = "APPLIED";
        draft.AppliedAtUtc = now;
        draft.AppliedBy = actor;
        draft.MaintenanceCycleId = maintenanceCycleId;
        draft.UpdatedBy = actor;
        draft.UpdatedAtUtc = now;
        await _draftRepo.UpdateAsync(draft.Id, draft);

        await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
        {
            Category = "Balance",
            Action = "ApplyBalanceDraftInMaintenance",
            TargetId = draft.Id,
            TargetType = "BalancePatchDraft",
            TargetLabel = $"Draft -> Maintenance {maintenanceCycleId}",
            ActorUsername = actor,
            ActorRole = "Admin",
            Rationale = $"Atomically applied {appliedCount} staged balance change(s) to live definitions during maintenance.",
            Timestamp = now
        });

        return appliedCount;
    }

    private async Task<(string Name, BalanceStatSnapshot Current, int? ResolvedGrade)> ResolveLiveEntityStatsAsync(
        string entityType,
        int entityId,
        int? requestedGrade)
    {
        if (entityType == "UNIT")
        {
            var units = await _unitRepo.GetAllAsync();
            var unit = units.FirstOrDefault(u => u.UId == entityId)
                ?? throw new KeyNotFoundException($"UnitDefinition UId={entityId} not found.");
            int grade = requestedGrade ?? unit.StatsByGrade.FirstOrDefault()?.Grade ?? 1;
            var stats = unit.StatsByGrade.FirstOrDefault(g => g.Grade == grade)
                ?? throw new KeyNotFoundException($"Grade {grade} not found for Unit UId={entityId}.");

            return (unit.UnitName, new BalanceStatSnapshot
            {
                MaxHP = stats.MaxHP,
                Speed = stats.Speed,
                MaxSkillPoint = stats.MaxSkillPoint,
                DamageMultiplier = stats.DamageMultiplier,
                DamageReduction = stats.DamageReduction
            }, grade);
        }

        if (entityType == "WEAPON")
        {
            var weapons = await _weaponRepo.GetAllAsync();
            var weapon = weapons.FirstOrDefault(w => w.WeaponId == entityId)
                ?? throw new KeyNotFoundException($"WeaponDefinition WeaponId={entityId} not found.");
            var mods = weapon.StatModifiers ?? new EquipmentStatModifiers();
            return (weapon.Name, new BalanceStatSnapshot
            {
                MaxHP = mods.MaxHP,
                Speed = mods.Speed,
                MaxSkillPoint = mods.MaxSkillPoint,
                DamageMultiplier = mods.DamageMultiplier,
                DamageReduction = mods.DamageReduction
            }, null);
        }

        var trinkets = await _trinketRepo.GetAllAsync();
        var trinket = trinkets.FirstOrDefault(t => t.TrinketId == entityId)
            ?? throw new KeyNotFoundException($"TrinketDefinition TrinketId={entityId} not found.");
        var tMods = trinket.StatModifiers ?? new EquipmentStatModifiers();
        return (trinket.Name, new BalanceStatSnapshot
        {
            MaxHP = tMods.MaxHP,
            Speed = tMods.Speed,
            MaxSkillPoint = tMods.MaxSkillPoint,
            DamageMultiplier = tMods.DamageMultiplier,
            DamageReduction = tMods.DamageReduction
        }, null);
    }
}
