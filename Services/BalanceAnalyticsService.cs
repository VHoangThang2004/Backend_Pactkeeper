using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;

namespace GameInventoryApi.Services;

public class BalanceAnalyticsService : IBalanceAnalyticsService
{
    private const double WinRateHighThreshold = 0.60;
    private const double WinRateLowThreshold = 0.40;

    private readonly IMongoRepository<MatchUnitTelemetry> _telemetryRepo;
    private readonly IMatchHistoryService _historyService;
    private readonly IGameVersionService _gameVersionService;
    private readonly IUnitDefinitionService _unitService;
    private readonly IWeaponDefinitionService _weaponService;
    private readonly ITrinketDefinitionService _trinketService;
    private readonly ISkillDefinitionService _skillService;

    public BalanceAnalyticsService(
        IMongoRepository<MatchUnitTelemetry> telemetryRepo,
        IMatchHistoryService historyService,
        IGameVersionService gameVersionService,
        IUnitDefinitionService unitService,
        IWeaponDefinitionService weaponService,
        ITrinketDefinitionService trinketService,
        ISkillDefinitionService skillService)
    {
        _telemetryRepo = telemetryRepo;
        _historyService = historyService;
        _gameVersionService = gameVersionService;
        _unitService = unitService;
        _weaponService = weaponService;
        _trinketService = trinketService;
        _skillService = skillService;
    }

    public async Task<MatchUnitTelemetry> RecordTelemetryAsync(MatchUnitTelemetry telemetry)
    {
        if (telemetry.CreatedAt == default)
        {
            telemetry.CreatedAt = DateTime.UtcNow;
        }
        await _telemetryRepo.CreateAsync(telemetry);
        return telemetry;
    }

    public async Task<BalanceAnalyticsResponseDto> GetBalanceMetricsAsync(BalanceAnalyticsFilterDto filter)
    {
        var versionConfig = await _gameVersionService.GetVersionConfigAsync();
        string currentPatch = string.IsNullOrWhiteSpace(versionConfig?.LatestVersion)
            ? "1.0.0"
            : versionConfig.LatestVersion.Trim();

        // Pre-fetch definition metadata for human-readable labels and SkillId -> EquipmentId mapping
        var allUnits = await _unitService.GetAllAsync();
        var allWeapons = await _weaponService.GetAllAsync();
        var allTrinkets = await _trinketService.GetAllAsync();
        var allSkills = await _skillService.GetAllAsync();

        var unitDefs = allUnits.ToDictionary(u => u.UId, u => u.UnitName);
        var weaponDefs = allWeapons.ToDictionary(w => w.WeaponId, w => w.Name);
        var trinketDefs = allTrinkets.ToDictionary(t => t.TrinketId, t => t.Name);
        var skillDefs = allSkills
            .GroupBy(s => s.SkillId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var name = g.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                    return !string.IsNullOrWhiteSpace(name) ? name.Trim() : $"Skill {g.Key}";
                });

        var weaponBySkill = allWeapons
            .Where(w => w.SkillId > 0)
            .GroupBy(w => w.SkillId)
            .ToDictionary(g => g.Key, g => g.First().WeaponId);

        var trinketBySkill = allTrinkets
            .Where(t => t.SkillId > 0)
            .GroupBy(t => t.SkillId)
            .ToDictionary(g => g.Key, g => g.First().TrinketId);

        var availablePatchSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { currentPatch };
        string? requestedPatch = string.IsNullOrWhiteSpace(filter.PatchVersion) ? null : filter.PatchVersion.Trim();
        string? requestedMode = string.IsNullOrWhiteSpace(filter.Mode) ? null : filter.Mode.Trim();

        // 1. Explicit telemetry records (e.g. POST /api/analytics/telemetry & self-test)
        var allTelemetry = await _telemetryRepo.GetAllAsync();
        var matches = new List<MatchUnitTelemetry>();
        var recordedMatchIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in allTelemetry)
        {
            if (t == null) continue;

            bool isTestPatch = !string.IsNullOrWhiteSpace(t.PatchVersion) &&
                               t.PatchVersion.StartsWith("test_patch_", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(t.PatchVersion) && !isTestPatch)
            {
                availablePatchSet.Add(t.PatchVersion.Trim());
            }

            if (requestedPatch == null && isTestPatch) continue;
            if (requestedPatch != null && !string.Equals(t.PatchVersion?.Trim(), requestedPatch, StringComparison.OrdinalIgnoreCase)) continue;
            if (requestedMode != null && !string.Equals(t.Mode?.Trim(), requestedMode, StringComparison.OrdinalIgnoreCase)) continue;
            if (filter.FromDate.HasValue && t.CreatedAt < filter.FromDate.Value) continue;
            if (filter.ToDate.HasValue && t.CreatedAt > filter.ToDate.Value) continue;

            matches.Add(t);
            if (!string.IsNullOrWhiteSpace(t.MatchId))
            {
                recordedMatchIds.Add(t.MatchId);
            }
        }

        // 2. Real completed PvP/Ranked/Friendly matches stored in MatchHistory
        var historyMatches = await _historyService.GetAllAsync();
        foreach (var h in historyMatches)
        {
            if (h == null ||
                !string.Equals(h.Status, "completed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(h.Mode, "story", StringComparison.OrdinalIgnoreCase) ||
                h.Result?.AfterMatchTeamData == null ||
                h.Result.AfterMatchTeamData.Count == 0)
            {
                continue;
            }

            string matchPatch = !string.IsNullOrWhiteSpace(h.PatchVersion)
                ? h.PatchVersion.Trim()
                : currentPatch;

            if (!matchPatch.StartsWith("test_patch_", StringComparison.OrdinalIgnoreCase))
            {
                availablePatchSet.Add(matchPatch);
            }

            if (!string.IsNullOrWhiteSpace(h.MatchId) && recordedMatchIds.Contains(h.MatchId))
            {
                continue;
            }

            if (requestedPatch != null && !string.Equals(matchPatch, requestedPatch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (requestedMode != null && !string.Equals(h.Mode?.Trim(), requestedMode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var matchTime = h.CompletedAt != default ? h.CompletedAt : h.CreatedAt;
            if (filter.FromDate.HasValue && matchTime < filter.FromDate.Value) continue;
            if (filter.ToDate.HasValue && matchTime > filter.ToDate.Value) continue;

            var converted = ConvertHistoryToTelemetry(h, matchPatch, weaponBySkill, trinketBySkill);
            if (converted != null && converted.Units.Count > 0)
            {
                matches.Add(converted);
                if (!string.IsNullOrWhiteSpace(h.MatchId))
                {
                    recordedMatchIds.Add(h.MatchId);
                }
            }
        }

        var availablePatches = availablePatchSet
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int totalMatches = matches.Count;

        var response = new BalanceAnalyticsResponseDto
        {
            PatchVersion = filter.PatchVersion,
            AvailablePatchVersions = availablePatches,
            Mode = filter.Mode,
            TotalMatches = totalMatches
        };

        if (totalMatches == 0)
        {
            return response;
        }

        // Aggregation buckets
        var unitStats = new Dictionary<int, EntityStatAccumulator>();
        var weaponStats = new Dictionary<int, EntityStatAccumulator>();
        var trinketStats = new Dictionary<int, EntityStatAccumulator>();
        var skillStats = new Dictionary<int, EntityStatAccumulator>();

        foreach (var match in matches)
        {
            string winnerId = match.WinnerId;

            foreach (var unit in match.Units)
            {
                bool isWinner = !string.IsNullOrEmpty(winnerId) &&
                                string.Equals(unit.PlayerId, winnerId, StringComparison.OrdinalIgnoreCase);

                // Accumulate Unit
                if (unit.UnitUId > 0)
                {
                    Accumulate(unitStats, unit.UnitUId, isWinner, unit.Survived, unit.DamageDealt);
                }

                // Accumulate Weapon
                if (unit.WeaponId > 0)
                {
                    Accumulate(weaponStats, unit.WeaponId, isWinner, unit.Survived, unit.DamageDealt);
                }

                // Accumulate Trinket
                if (unit.TrinketId > 0)
                {
                    Accumulate(trinketStats, unit.TrinketId, isWinner, unit.Survived, unit.DamageDealt);
                }

                // Accumulate Skills
                if (unit.SkillIds != null)
                {
                    foreach (var skillId in unit.SkillIds.Distinct())
                    {
                        if (skillId > 0)
                        {
                            Accumulate(skillStats, skillId, isWinner, unit.Survived, unit.DamageDealt);
                        }
                    }
                }
            }
        }

        response.Units = BuildMetrics(unitStats, "Unit", totalMatches, id => unitDefs.GetValueOrDefault(id, $"Unit #{id}"), WinRateHighThreshold, WinRateLowThreshold);
        response.Weapons = BuildMetrics(weaponStats, "Weapon", totalMatches, id => weaponDefs.GetValueOrDefault(id, $"Weapon #{id}"), WinRateHighThreshold, WinRateLowThreshold);
        response.Trinkets = BuildMetrics(trinketStats, "Trinket", totalMatches, id => trinketDefs.GetValueOrDefault(id, $"Trinket #{id}"), WinRateHighThreshold, WinRateLowThreshold);
        response.Skills = BuildMetrics(skillStats, "Skill", totalMatches, id => skillDefs.GetValueOrDefault(id, $"Skill #{id}"), WinRateHighThreshold, WinRateLowThreshold);

        return response;
    }

    private static MatchUnitTelemetry? ConvertHistoryToTelemetry(
        MatchHistory history,
        string patchVersion,
        Dictionary<int, int> weaponBySkill,
        Dictionary<int, int> trinketBySkill)
    {
        if (history.Result?.AfterMatchTeamData == null || history.Result.AfterMatchTeamData.Count == 0)
        {
            return null;
        }

        var unitItems = new List<UnitTelemetryItem>();
        foreach (var team in history.Result.AfterMatchTeamData)
        {
            if (team == null) continue;

            var loadoutByUnitId = (team.Loadout ?? [])
                .GroupBy(l => l.UId)
                .ToDictionary(g => g.Key, g => g.First());

            if (team.Units != null && team.Units.Count > 0)
            {
                foreach (var u in team.Units)
                {
                    loadoutByUnitId.TryGetValue(u.UId, out var loadout);
                    int weaponId = ResolveWeaponId(loadout, weaponBySkill);
                    int trinketId = ResolveTrinketId(loadout, trinketBySkill);

                    unitItems.Add(new UnitTelemetryItem
                    {
                        PlayerId = team.PlayerId,
                        UnitUId = u.UId,
                        WeaponId = weaponId,
                        TrinketId = trinketId,
                        SkillIds = CollectSkillIds(loadout, u.SkillUses),
                        Survived = u.Alive,
                        DamageDealt = u.DamageDealt,
                        DamageTaken = u.DamageTaken,
                        HealingDone = u.HealingDone,
                        Kills = u.Kills
                    });
                }
            }
            else if (team.Loadout != null && team.Loadout.Count > 0)
            {
                foreach (var loadout in team.Loadout)
                {
                    int weaponId = ResolveWeaponId(loadout, weaponBySkill);
                    int trinketId = ResolveTrinketId(loadout, trinketBySkill);

                    unitItems.Add(new UnitTelemetryItem
                    {
                        PlayerId = team.PlayerId,
                        UnitUId = loadout.UId,
                        WeaponId = weaponId,
                        TrinketId = trinketId,
                        SkillIds = CollectSkillIds(loadout, null),
                        Survived = team.UnitsAlive > 0,
                        DamageDealt = 0,
                        DamageTaken = 0,
                        HealingDone = 0,
                        Kills = 0
                    });
                }
            }
        }

        if (unitItems.Count == 0) return null;

        return new MatchUnitTelemetry
        {
            MatchId = history.MatchId,
            MatchHistoryId = history.Id,
            PatchVersion = patchVersion,
            Mode = string.IsNullOrWhiteSpace(history.Mode) ? "pvp" : history.Mode.Trim().ToLowerInvariant(),
            WinnerId = history.Result.WinnerId ?? string.Empty,
            CreatedAt = history.CompletedAt != default ? history.CompletedAt : history.CreatedAt,
            Units = unitItems
        };
    }

    private static int ResolveWeaponId(LoadoutUnitData? loadout, Dictionary<int, int> weaponBySkill)
    {
        if (loadout == null) return 0;
        if (loadout.WeaponId > 0) return loadout.WeaponId;
        return loadout.WeaponSkillId > 0 && weaponBySkill.TryGetValue(loadout.WeaponSkillId, out int wId)
            ? wId
            : 0;
    }

    private static int ResolveTrinketId(LoadoutUnitData? loadout, Dictionary<int, int> trinketBySkill)
    {
        if (loadout == null) return 0;
        if (loadout.TrinketId > 0) return loadout.TrinketId;
        return loadout.TrinketSkillId > 0 && trinketBySkill.TryGetValue(loadout.TrinketSkillId, out int tId)
            ? tId
            : 0;
    }

    private static List<int> CollectSkillIds(LoadoutUnitData? loadout, List<SkillUseData>? skillUses)
    {
        var ids = new HashSet<int>();
        if (loadout != null)
        {
            if (loadout.PassiveSkillId > 0) ids.Add(loadout.PassiveSkillId);
            if (loadout.MovementSkillId > 0) ids.Add(loadout.MovementSkillId);
            if (loadout.WeaponSkillId > 0) ids.Add(loadout.WeaponSkillId);
            if (loadout.ClassSkillId > 0) ids.Add(loadout.ClassSkillId);
            if (loadout.TrinketSkillId > 0) ids.Add(loadout.TrinketSkillId);
        }
        if (skillUses != null)
        {
            foreach (var usage in skillUses)
            {
                if (usage.SkillId > 0) ids.Add(usage.SkillId);
            }
        }
        return ids.ToList();
    }

    private static void Accumulate(
        Dictionary<int, EntityStatAccumulator> dict,
        int id,
        bool isWinner,
        bool survived,
        int damage)
    {
        if (!dict.TryGetValue(id, out var acc))
        {
            acc = new EntityStatAccumulator();
            dict[id] = acc;
        }

        acc.PickCount++;
        if (isWinner) acc.WinCount++;
        if (survived) acc.SurvivedCount++;
        acc.TotalDamage += damage;
    }

    private static List<BalanceMetricItemDto> BuildMetrics(
        Dictionary<int, EntityStatAccumulator> dict,
        string category,
        int totalMatches,
        Func<int, string> nameLookup,
        double highThreshold,
        double lowThreshold)
    {
        return dict.Select(kvp =>
        {
            int id = kvp.Key;
            var acc = kvp.Value;
            double pickRate = totalMatches > 0 ? Math.Round((double)acc.PickCount / totalMatches, 4) : 0;
            double winRate = acc.PickCount > 0 ? Math.Round((double)acc.WinCount / acc.PickCount, 4) : 0;
            double survivalRate = acc.PickCount > 0 ? Math.Round((double)acc.SurvivedCount / acc.PickCount, 4) : 0;
            double avgDamage = acc.PickCount > 0 ? Math.Round((double)acc.TotalDamage / acc.PickCount, 1) : 0;

            bool isOutlier = winRate >= highThreshold || winRate <= lowThreshold;

            return new BalanceMetricItemDto
            {
                Id = id,
                Name = nameLookup(id),
                Category = category,
                TotalMatches = totalMatches,
                PickCount = acc.PickCount,
                PickRate = pickRate,
                WinCount = acc.WinCount,
                WinRate = winRate,
                SurvivedCount = acc.SurvivedCount,
                SurvivalRate = survivalRate,
                AvgDamage = avgDamage,
                IsOutlier = isOutlier
            };
        })
        .OrderByDescending(m => m.PickCount)
        .ToList();
    }

    private class EntityStatAccumulator
    {
        public int PickCount { get; set; }
        public int WinCount { get; set; }
        public int SurvivedCount { get; set; }
        public long TotalDamage { get; set; }
    }
}
