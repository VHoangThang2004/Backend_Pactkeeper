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
    private readonly IMongoRepository<BalanceVersionSnapshot>? _snapshotRepo;
    private readonly IMongoRepository<AdminAuditLog>? _auditRepo;

    public BalanceAnalyticsService(
        IMongoRepository<MatchUnitTelemetry> telemetryRepo,
        IMatchHistoryService historyService,
        IGameVersionService gameVersionService,
        IUnitDefinitionService unitService,
        IWeaponDefinitionService weaponService,
        ITrinketDefinitionService trinketService,
        ISkillDefinitionService skillService,
        IMongoRepository<BalanceVersionSnapshot>? snapshotRepo = null,
        IMongoRepository<AdminAuditLog>? auditRepo = null)
    {
        _telemetryRepo = telemetryRepo;
        _historyService = historyService;
        _gameVersionService = gameVersionService;
        _unitService = unitService;
        _weaponService = weaponService;
        _trinketService = trinketService;
        _skillService = skillService;
        _snapshotRepo = snapshotRepo;
        _auditRepo = auditRepo;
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

        DateTime? activeUpdatedAt = versionConfig != null && versionConfig.UpdatedAt != default
            ? versionConfig.UpdatedAt
            : null;
        DateTime? activeWindowStartUtc = versionConfig != null && versionConfig.BalanceWindowStartUtc != default
            ? versionConfig.BalanceWindowStartUtc
            : activeUpdatedAt;

        var releaseTimelineAsc = (versionConfig?.ReleaseHistory ?? [])
            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Version))
            .OrderBy(r => r.ReleasedAtUtc)
            .ToList();

        // Anchor the current live version's balance window to its true release start so a
        // non-version maintenance cannot hide earlier matches from the same version.
        var activeRelease = releaseTimelineAsc.FirstOrDefault(r =>
            string.Equals(r.Version.Trim(), currentPatch, StringComparison.OrdinalIgnoreCase));
        if (activeRelease != null && activeRelease.ReleasedAtUtc != default)
        {
            if (!activeWindowStartUtc.HasValue || activeWindowStartUtc.Value > activeRelease.ReleasedAtUtc)
            {
                activeWindowStartUtc = activeRelease.ReleasedAtUtc;
            }
        }
        else if (activeUpdatedAt.HasValue && (!activeWindowStartUtc.HasValue || activeWindowStartUtc.Value > activeUpdatedAt.Value))
        {
            activeWindowStartUtc = activeUpdatedAt.Value;
        }

        string? requestedPatch = string.IsNullOrWhiteSpace(filter.PatchVersion) ? null : filter.PatchVersion.Trim();
        var requestedRelease = requestedPatch != null
            ? releaseTimelineAsc.FirstOrDefault(r =>
                string.Equals(r.Version.Trim(), requestedPatch, StringComparison.OrdinalIgnoreCase))
            : null;
        bool isRequestingHistoricalPatch = requestedRelease != null &&
            !string.Equals(requestedRelease.Version.Trim(), currentPatch, StringComparison.OrdinalIgnoreCase);

        // Resolve effective time window
        DateTime? effectiveFromDate = filter.FromDate;
        DateTime? effectiveToDate = filter.ToDate;
        string windowScope = "ALL_TIME";

        if (isRequestingHistoricalPatch && !effectiveFromDate.HasValue && !effectiveToDate.HasValue)
        {
            effectiveFromDate = requestedRelease!.ReleasedAtUtc;
            effectiveToDate = requestedRelease.EndedAtUtc;
            windowScope = "VERSION_WINDOW";
        }
        else if (filter.SinceLastUpdate && !effectiveFromDate.HasValue && activeWindowStartUtc.HasValue)
        {
            effectiveFromDate = activeWindowStartUtc.Value;
            windowScope = "SINCE_LAST_UPDATE";
        }
        else if (effectiveFromDate.HasValue || effectiveToDate.HasValue)
        {
            windowScope = filter.SinceLastUpdate ? "SINCE_LAST_UPDATE" : "CUSTOM_RANGE";
        }
        else if (requestedRelease != null)
        {
            effectiveFromDate = requestedRelease.ReleasedAtUtc;
            effectiveToDate = requestedRelease.EndedAtUtc;
            windowScope = "VERSION_WINDOW";
        }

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
        foreach (var rel in releaseTimelineAsc)
        {
            availablePatchSet.Add(rel.Version.Trim());
        }
        string? requestedMode = string.IsNullOrWhiteSpace(filter.Mode) ||
                                string.Equals(filter.Mode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : filter.Mode.Trim();

        // Include patch versions known from saved snapshots as well
        if (_snapshotRepo != null)
        {
            var savedSnaps = await _snapshotRepo.GetAllAsync();
            foreach (var s in savedSnaps)
            {
                if (!string.IsNullOrWhiteSpace(s?.PatchVersion) &&
                    !s.PatchVersion.StartsWith("test_patch_", StringComparison.OrdinalIgnoreCase))
                {
                    availablePatchSet.Add(s.PatchVersion.Trim());
                }
            }
        }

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
            if (effectiveFromDate.HasValue && t.CreatedAt < effectiveFromDate.Value) continue;
            if (effectiveToDate.HasValue && t.CreatedAt > effectiveToDate.Value) continue;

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

            var matchTime = h.CompletedAt != default ? h.CompletedAt : h.CreatedAt;

            // Resolve true patch version from official release timeline when available,
            // so historical matches recorded before GameVersionConfig was bumped map accurately to their release window.
            string matchPatch;
            bool isTestHistoryPatch = !string.IsNullOrWhiteSpace(h.PatchVersion) &&
                                      h.PatchVersion.StartsWith("test_patch_", StringComparison.OrdinalIgnoreCase);
            if (isTestHistoryPatch)
            {
                matchPatch = h.PatchVersion.Trim();
            }
            else if (releaseTimelineAsc.Count > 0 && matchTime != default)
            {
                matchPatch = ResolvePatchVersionByTimestamp(matchTime, releaseTimelineAsc, h.PatchVersion);
            }
            else if (!string.IsNullOrWhiteSpace(h.PatchVersion))
            {
                matchPatch = h.PatchVersion.Trim();
            }
            else if (activeWindowStartUtc.HasValue && matchTime != default && matchTime < activeWindowStartUtc.Value)
            {
                matchPatch = "legacy";
            }
            else
            {
                matchPatch = currentPatch;
            }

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

            if (effectiveFromDate.HasValue && matchTime < effectiveFromDate.Value) continue;
            if (effectiveToDate.HasValue && matchTime >= effectiveToDate.Value && windowScope == "VERSION_WINDOW") continue;
            if (effectiveToDate.HasValue && matchTime > effectiveToDate.Value && windowScope != "VERSION_WINDOW") continue;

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
            TotalMatches = totalMatches,
            ActiveVersion = currentPatch,
            ActiveVersionUpdatedAt = activeUpdatedAt,
            BalanceWindowStartUtc = activeWindowStartUtc,
            BalanceBaselineNote = versionConfig?.BalanceBaselineNote,
            AppliedFromDate = effectiveFromDate,
            AppliedToDate = effectiveToDate,
            WindowScope = windowScope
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

                if (unit.UnitUId > 0)
                {
                    Accumulate(unitStats, unit.UnitUId, isWinner, unit.Survived, unit.DamageDealt);
                }

                if (unit.WeaponId > 0)
                {
                    Accumulate(weaponStats, unit.WeaponId, isWinner, unit.Survived, unit.DamageDealt);
                }

                if (unit.TrinketId > 0)
                {
                    Accumulate(trinketStats, unit.TrinketId, isWinner, unit.Survived, unit.DamageDealt);
                }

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

    public async Task<BalanceSnapshotDetailDto> CreateSnapshotAsync(CreateBalanceSnapshotDto dto, string? adminUsername)
    {
        if (_snapshotRepo == null)
        {
            throw new InvalidOperationException("BalanceVersionSnapshot repository is not configured.");
        }

        var versionConfig = await _gameVersionService.GetVersionConfigAsync();
        string patchVersion = !string.IsNullOrWhiteSpace(dto.PatchVersion)
            ? dto.PatchVersion.Trim()
            : (!string.IsNullOrWhiteSpace(versionConfig?.LatestVersion) ? versionConfig.LatestVersion.Trim() : "1.0.0");

        string mode = string.IsNullOrWhiteSpace(dto.Mode) ||
                      string.Equals(dto.Mode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
            ? "ALL"
            : dto.Mode.Trim().ToUpperInvariant();

        var now = DateTime.UtcNow;
        DateTime? windowStart = dto.FromDate;
        if (!windowStart.HasValue && dto.SinceLastUpdate && versionConfig != null)
        {
            windowStart = versionConfig.BalanceWindowStartUtc != default
                ? versionConfig.BalanceWindowStartUtc
                : (versionConfig.UpdatedAt != default ? versionConfig.UpdatedAt : null);
        }
        DateTime windowEnd = dto.ToDate ?? now;

        var filter = new BalanceAnalyticsFilterDto
        {
            PatchVersion = patchVersion,
            Mode = mode == "ALL" ? null : mode,
            FromDate = windowStart,
            ToDate = windowEnd,
            SinceLastUpdate = false
        };

        var metrics = await GetBalanceMetricsAsync(filter);
        int outlierCount =
            metrics.Units.Count(x => x.IsOutlier) +
            metrics.Weapons.Count(x => x.IsOutlier) +
            metrics.Trinkets.Count(x => x.IsOutlier) +
            metrics.Skills.Count(x => x.IsOutlier);

        string triggerType = !string.IsNullOrWhiteSpace(dto.TriggerType)
            ? dto.TriggerType.Trim().ToUpperInvariant()
            : (dto.ResetBalanceBaseline ? "HOTFIX_BASELINE" : "MANUAL");

        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
        string label = !string.IsNullOrWhiteSpace(dto.Label)
            ? dto.Label.Trim()
            : $"v{patchVersion} Snapshot ({now:yyyy-MM-dd HH:mm} UTC)";

        var snapshot = new BalanceVersionSnapshot
        {
            PatchVersion = patchVersion,
            Label = label,
            Mode = mode,
            WindowStartUtc = windowStart,
            WindowEndUtc = windowEnd,
            TriggerType = triggerType,
            PatchNotes = dto.PatchNotes ?? versionConfig?.PatchNotes,
            TotalMatches = metrics.TotalMatches,
            OutlierCount = outlierCount,
            Units = metrics.Units,
            Weapons = metrics.Weapons,
            Trinkets = metrics.Trinkets,
            Skills = metrics.Skills,
            CreatedAt = now,
            CreatedBy = actor
        };

        await _snapshotRepo.CreateAsync(snapshot);

        if (dto.ResetBalanceBaseline)
        {
            await _gameVersionService.ResetBalanceWindowBaselineAsync(
                $"Baseline reset after snapshot '{label}'",
                actor);
        }

        if (_auditRepo != null)
        {
            await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
            {
                Category = "Balance",
                Action = "CreateBalanceSnapshot",
                TargetId = snapshot.Id,
                TargetType = "BalanceVersionSnapshot",
                TargetLabel = $"{snapshot.Label} (v{snapshot.PatchVersion})",
                ActorUsername = actor,
                ActorRole = "Admin",
                Rationale = $"Saved balance snapshot ({snapshot.TriggerType}, {snapshot.TotalMatches} matches, {snapshot.OutlierCount} outliers, resetBaseline={dto.ResetBalanceBaseline})",
                Timestamp = now
            });
        }

        return ToDetailDto(snapshot);
    }

    public async Task<List<BalanceSnapshotSummaryDto>> BackfillOfficialVersionSnapshotsAsync(string? adminUsername)
    {
        if (_snapshotRepo == null) return [];

        var versionConfig = await _gameVersionService.GetVersionConfigAsync();
        var releaseTimelineAsc = (versionConfig?.ReleaseHistory ?? [])
            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Version) && r.EndedAtUtc.HasValue)
            .OrderBy(r => r.ReleasedAtUtc)
            .ToList();

        if (releaseTimelineAsc.Count == 0)
        {
            return await GetSnapshotsAsync();
        }

        var existingSnapshots = await _snapshotRepo.GetAllAsync();
        var existingByPatch = new HashSet<string>(
            existingSnapshots
                .Where(s => s != null &&
                            !string.IsNullOrWhiteSpace(s.PatchVersion) &&
                            (string.Equals(s.TriggerType, "BACKFILL_HISTORY", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(s.TriggerType, "AUTO_ON_VERSION_PUBLISH", StringComparison.OrdinalIgnoreCase)))
                .Select(s => s.PatchVersion.Trim()),
            StringComparer.OrdinalIgnoreCase);

        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "System" : adminUsername.Trim();

        foreach (var rel in releaseTimelineAsc)
        {
            string ver = rel.Version.Trim();
            if (existingByPatch.Contains(ver)) continue;

            // Format Vietnam local dates (UTC+7) cleanly in label
            var startVn = rel.ReleasedAtUtc.AddHours(7);
            var endVn = rel.EndedAtUtc!.Value.AddHours(7);
            string label = $"v{ver} Official Window ({startVn:dd/MM} – {endVn:dd/MM/yyyy})";

            await CreateSnapshotAsync(new CreateBalanceSnapshotDto
            {
                PatchVersion = ver,
                Label = label,
                Mode = "ALL",
                FromDate = rel.ReleasedAtUtc,
                ToDate = rel.EndedAtUtc.Value.AddTicks(-1),
                SinceLastUpdate = false,
                ResetBalanceBaseline = false,
                TriggerType = "BACKFILL_HISTORY",
                PatchNotes = string.IsNullOrWhiteSpace(rel.PatchNotes) ? $"Official build {rel.FileName}" : rel.PatchNotes
            }, actor);
        }

        return await GetSnapshotsAsync();
    }

    private static string ResolvePatchVersionByTimestamp(
        DateTime matchTime,
        List<GameVersionReleaseEntry> releaseTimelineAsc,
        string? storedPatchVersion)
    {
        for (int i = releaseTimelineAsc.Count - 1; i >= 0; i--)
        {
            var rel = releaseTimelineAsc[i];
            if (matchTime >= rel.ReleasedAtUtc && (!rel.EndedAtUtc.HasValue || matchTime < rel.EndedAtUtc.Value))
            {
                return rel.Version.Trim();
            }
        }

        // Match occurred before the earliest tracked release (before 18/11/2026)
        return !string.IsNullOrWhiteSpace(storedPatchVersion)
            ? storedPatchVersion.Trim()
            : "legacy";
    }

    public async Task<List<BalanceSnapshotSummaryDto>> GetSnapshotsAsync(string? patchVersion = null)
    {
        if (_snapshotRepo == null) return [];

        var all = await _snapshotRepo.GetAllAsync();
        IEnumerable<BalanceVersionSnapshot> query = all.Where(s => s != null);

        if (!string.IsNullOrWhiteSpace(patchVersion) &&
            !string.Equals(patchVersion.Trim(), "ALL", StringComparison.OrdinalIgnoreCase))
        {
            string target = patchVersion.Trim();
            query = query.Where(s => string.Equals(s.PatchVersion?.Trim(), target, StringComparison.OrdinalIgnoreCase));
        }

        return query
            .OrderByDescending(s => s.CreatedAt)
            .Select(ToSummaryDto)
            .ToList();
    }

    public async Task<BalanceSnapshotDetailDto?> GetSnapshotByIdAsync(string id)
    {
        if (_snapshotRepo == null || string.IsNullOrWhiteSpace(id)) return null;
        var entity = await _snapshotRepo.GetByIdAsync(id);
        return entity == null ? null : ToDetailDto(entity);
    }

    public async Task<bool> DeleteSnapshotAsync(string id, string? adminUsername)
    {
        if (_snapshotRepo == null || string.IsNullOrWhiteSpace(id)) return false;

        var existing = await _snapshotRepo.GetByIdAsync(id);
        if (existing == null) return false;

        await _snapshotRepo.DeleteAsync(id);

        if (_auditRepo != null)
        {
            string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
            await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
            {
                Category = "Balance",
                Action = "DeleteBalanceSnapshot",
                TargetId = id,
                TargetType = "BalanceVersionSnapshot",
                TargetLabel = $"{existing.Label} (v{existing.PatchVersion})",
                ActorUsername = actor,
                ActorRole = "Admin",
                Rationale = $"Deleted balance snapshot for v{existing.PatchVersion}",
                Timestamp = DateTime.UtcNow
            });
        }

        return true;
    }

    public async Task<BalanceComparisonResponseDto?> CompareAsync(
        string baseSnapshotId,
        string? targetSnapshotId,
        bool targetLive = false,
        string? mode = null)
    {
        if (_snapshotRepo == null || string.IsNullOrWhiteSpace(baseSnapshotId)) return null;

        var baseSnap = await _snapshotRepo.GetByIdAsync(baseSnapshotId);
        if (baseSnap == null) return null;

        BalanceComparisonEndpointDto targetEndpoint;
        List<BalanceMetricItemDto> targetUnits;
        List<BalanceMetricItemDto> targetWeapons;
        List<BalanceMetricItemDto> targetTrinkets;
        List<BalanceMetricItemDto> targetSkills;

        if (targetLive || string.IsNullOrWhiteSpace(targetSnapshotId))
        {
            var versionConfig = await _gameVersionService.GetVersionConfigAsync();
            string activeVer = string.IsNullOrWhiteSpace(versionConfig?.LatestVersion)
                ? "1.0.0"
                : versionConfig.LatestVersion.Trim();

            var liveMetrics = await GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto
            {
                PatchVersion = activeVer,
                Mode = mode,
                SinceLastUpdate = true
            });

            int liveOutliers =
                liveMetrics.Units.Count(x => x.IsOutlier) +
                liveMetrics.Weapons.Count(x => x.IsOutlier) +
                liveMetrics.Trinkets.Count(x => x.IsOutlier) +
                liveMetrics.Skills.Count(x => x.IsOutlier);

            targetEndpoint = new BalanceComparisonEndpointDto
            {
                Source = "LIVE_CURRENT",
                SnapshotId = null,
                PatchVersion = activeVer,
                Label = $"Live v{activeVer} (Since Last Update)",
                WindowStartUtc = liveMetrics.AppliedFromDate ?? liveMetrics.BalanceWindowStartUtc,
                WindowEndUtc = DateTime.UtcNow,
                TotalMatches = liveMetrics.TotalMatches,
                OutlierCount = liveOutliers
            };
            targetUnits = liveMetrics.Units;
            targetWeapons = liveMetrics.Weapons;
            targetTrinkets = liveMetrics.Trinkets;
            targetSkills = liveMetrics.Skills;
        }
        else
        {
            var targetSnap = await _snapshotRepo.GetByIdAsync(targetSnapshotId);
            if (targetSnap == null) return null;

            targetEndpoint = new BalanceComparisonEndpointDto
            {
                Source = "SNAPSHOT",
                SnapshotId = targetSnap.Id,
                PatchVersion = targetSnap.PatchVersion,
                Label = targetSnap.Label,
                WindowStartUtc = targetSnap.WindowStartUtc,
                WindowEndUtc = targetSnap.WindowEndUtc,
                TotalMatches = targetSnap.TotalMatches,
                OutlierCount = targetSnap.OutlierCount
            };
            targetUnits = targetSnap.Units;
            targetWeapons = targetSnap.Weapons;
            targetTrinkets = targetSnap.Trinkets;
            targetSkills = targetSnap.Skills;
        }

        var baseEndpoint = new BalanceComparisonEndpointDto
        {
            Source = "SNAPSHOT",
            SnapshotId = baseSnap.Id,
            PatchVersion = baseSnap.PatchVersion,
            Label = baseSnap.Label,
            WindowStartUtc = baseSnap.WindowStartUtc,
            WindowEndUtc = baseSnap.WindowEndUtc,
            TotalMatches = baseSnap.TotalMatches,
            OutlierCount = baseSnap.OutlierCount
        };

        var unitsDiff = DiffCategory(baseSnap.Units, targetUnits, "Unit");
        var weaponsDiff = DiffCategory(baseSnap.Weapons, targetWeapons, "Weapon");
        var trinketsDiff = DiffCategory(baseSnap.Trinkets, targetTrinkets, "Trinket");
        var skillsDiff = DiffCategory(baseSnap.Skills, targetSkills, "Skill");

        var allDiffs = unitsDiff.Concat(weaponsDiff).Concat(trinketsDiff).Concat(skillsDiff).ToList();

        return new BalanceComparisonResponseDto
        {
            Base = baseEndpoint,
            Target = targetEndpoint,
            Summary = new BalanceComparisonSummaryDto
            {
                OutliersResolved = allDiffs.Count(d => d.OutlierStatus == "RESOLVED"),
                OutliersPersisting = allDiffs.Count(d => d.OutlierStatus == "PERSISTING"),
                NewOutliers = allDiffs.Count(d => d.OutlierStatus == "NEW_OUTLIER"),
                MatchVolumeDelta = targetEndpoint.TotalMatches - baseEndpoint.TotalMatches
            },
            Units = unitsDiff,
            Weapons = weaponsDiff,
            Trinkets = trinketsDiff,
            Skills = skillsDiff
        };
    }

    private static List<BalanceComparisonItemDto> DiffCategory(
        List<BalanceMetricItemDto> baseItems,
        List<BalanceMetricItemDto> targetItems,
        string category)
    {
        var baseMap = baseItems.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        var targetMap = targetItems.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        var allIds = baseMap.Keys.Union(targetMap.Keys);

        var result = new List<BalanceComparisonItemDto>();
        foreach (var id in allIds)
        {
            baseMap.TryGetValue(id, out var b);
            targetMap.TryGetValue(id, out var t);

            bool baseOutlier = b?.IsOutlier ?? false;
            bool targetOutlier = t?.IsOutlier ?? false;
            string status = (baseOutlier, targetOutlier) switch
            {
                (true, false) => "RESOLVED",
                (true, true) => "PERSISTING",
                (false, true) => "NEW_OUTLIER",
                _ => "BALANCED"
            };

            double baseWr = b?.WinRate ?? 0;
            double targetWr = t?.WinRate ?? 0;
            double basePr = b?.PickRate ?? 0;
            double targetPr = t?.PickRate ?? 0;
            double baseDmg = b?.AvgDamage ?? 0;
            double targetDmg = t?.AvgDamage ?? 0;

            result.Add(new BalanceComparisonItemDto
            {
                Id = id,
                Name = t?.Name ?? b?.Name ?? $"{category} #{id}",
                Category = category,
                BasePickCount = b?.PickCount ?? 0,
                TargetPickCount = t?.PickCount ?? 0,
                BasePickRate = basePr,
                TargetPickRate = targetPr,
                PickRateDelta = Math.Round(targetPr - basePr, 4),
                BaseWinRate = baseWr,
                TargetWinRate = targetWr,
                WinRateDelta = Math.Round(targetWr - baseWr, 4),
                BaseAvgDamage = baseDmg,
                TargetAvgDamage = targetDmg,
                AvgDamageDelta = Math.Round(targetDmg - baseDmg, 1),
                BaseIsOutlier = baseOutlier,
                TargetIsOutlier = targetOutlier,
                OutlierStatus = status
            });
        }

        return result
            .OrderByDescending(x => Math.Abs(x.WinRateDelta))
            .ThenByDescending(x => x.TargetPickCount)
            .ToList();
    }

    private static BalanceSnapshotSummaryDto ToSummaryDto(BalanceVersionSnapshot s) => new()
    {
        Id = s.Id,
        PatchVersion = s.PatchVersion,
        Label = s.Label,
        Mode = s.Mode,
        WindowStartUtc = s.WindowStartUtc,
        WindowEndUtc = s.WindowEndUtc,
        TriggerType = s.TriggerType,
        PatchNotes = s.PatchNotes,
        TotalMatches = s.TotalMatches,
        OutlierCount = s.OutlierCount,
        CreatedAt = s.CreatedAt,
        CreatedBy = s.CreatedBy
    };

    private static BalanceSnapshotDetailDto ToDetailDto(BalanceVersionSnapshot s) => new()
    {
        Id = s.Id,
        PatchVersion = s.PatchVersion,
        Label = s.Label,
        Mode = s.Mode,
        WindowStartUtc = s.WindowStartUtc,
        WindowEndUtc = s.WindowEndUtc,
        TriggerType = s.TriggerType,
        PatchNotes = s.PatchNotes,
        TotalMatches = s.TotalMatches,
        OutlierCount = s.OutlierCount,
        CreatedAt = s.CreatedAt,
        CreatedBy = s.CreatedBy,
        Units = s.Units,
        Weapons = s.Weapons,
        Trinkets = s.Trinkets,
        Skills = s.Skills
    };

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
