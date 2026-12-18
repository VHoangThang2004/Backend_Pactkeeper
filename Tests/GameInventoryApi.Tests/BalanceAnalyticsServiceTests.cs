using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

public class BalanceAnalyticsServiceTests
{
    private readonly Mock<IMongoRepository<MatchUnitTelemetry>> _telemetryRepo = new();
    private readonly Mock<IMatchHistoryService> _historySvc = new();
    private readonly Mock<IGameVersionService> _versionSvc = new();
    private readonly Mock<IUnitDefinitionService> _unitSvc = new();
    private readonly Mock<IWeaponDefinitionService> _weaponSvc = new();
    private readonly Mock<ITrinketDefinitionService> _trinketSvc = new();
    private readonly Mock<ISkillDefinitionService> _skillSvc = new();
    private readonly BalanceAnalyticsService _sut;

    public BalanceAnalyticsServiceTests()
    {
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto { LatestVersion = "0.9.1" });
        _unitSvc.Setup(u => u.GetAllAsync()).ReturnsAsync([
            new UnitDefinition { UId = 1, UnitName = "Shadow" },
            new UnitDefinition { UId = 2, UnitName = "Vanguard" }
        ]);
        _weaponSvc.Setup(w => w.GetAllAsync()).ReturnsAsync([]);
        _trinketSvc.Setup(t => t.GetAllAsync()).ReturnsAsync([]);
        _skillSvc.Setup(s => s.GetAllAsync()).ReturnsAsync([]);
        _historySvc.Setup(h => h.GetAllAsync()).ReturnsAsync([]);

        _sut = new BalanceAnalyticsService(
            _telemetryRepo.Object, _historySvc.Object, _versionSvc.Object,
            _unitSvc.Object, _weaponSvc.Object, _trinketSvc.Object, _skillSvc.Object);
    }

    private static MatchUnitTelemetry MakeMatch(string id, string patch, string mode, string winnerId, int uId, string playerId, int dmg = 100) => new()
    {
        MatchId = id,
        PatchVersion = patch,
        Mode = mode,
        WinnerId = winnerId,
        CreatedAt = DateTime.UtcNow,
        Units = [new UnitTelemetryItem { PlayerId = playerId, UnitUId = uId, Survived = playerId == winnerId, DamageDealt = dmg }]
    };

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public async Task UTCID01_GetBalanceMetricsAsync_AggregatesPickWinSurvivalAndAvgDamage()
    {
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([
            MakeMatch("m1", "0.9.1", "ranked", "p1", 1, "p1", 120),
            MakeMatch("m2", "0.9.1", "ranked", "p2", 1, "p1", 80)
        ]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        Assert.Equal(2, res.TotalMatches);
        var u1 = Assert.Single(res.Units);
        Assert.Equal("Shadow", u1.Name);
        Assert.Equal(0.5, u1.WinRate);
        Assert.Equal(1.0, u1.PickRate);
        Assert.Equal(100.0, u1.AvgDamage);
        Assert.False(u1.IsOutlier);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "B")]
    public async Task UTCID02_GetBalanceMetricsAsync_HighWinRateAt60Percent_FlagsOutlierTrue()
    {
        // 3 wins out of 5 = 0.60 exact boundary
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([
            MakeMatch("m1", "0.9.1", "ranked", "p1", 1, "p1"),
            MakeMatch("m2", "0.9.1", "ranked", "p1", 1, "p1"),
            MakeMatch("m3", "0.9.1", "ranked", "p1", 1, "p1"),
            MakeMatch("m4", "0.9.1", "ranked", "p2", 1, "p1"),
            MakeMatch("m5", "0.9.1", "ranked", "p2", 1, "p1"),
        ]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        var u1 = Assert.Single(res.Units);
        Assert.Equal(0.6, u1.WinRate);
        Assert.True(u1.IsOutlier);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public async Task UTCID03_GetBalanceMetricsAsync_LowWinRateAt40Percent_FlagsOutlierTrue()
    {
        // 2 wins out of 5 = 0.40 exact lower boundary
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([
            MakeMatch("m1", "0.9.1", "ranked", "p1", 2, "p1"),
            MakeMatch("m2", "0.9.1", "ranked", "p1", 2, "p1"),
            MakeMatch("m3", "0.9.1", "ranked", "p2", 2, "p1"),
            MakeMatch("m4", "0.9.1", "ranked", "p2", 2, "p1"),
            MakeMatch("m5", "0.9.1", "ranked", "p2", 2, "p1"),
        ]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        var u2 = Assert.Single(res.Units);
        Assert.Equal(0.4, u2.WinRate);
        Assert.True(u2.IsOutlier);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "N")]
    public async Task UTCID04_GetBalanceMetricsAsync_DefaultFilter_ExcludesTestPatchRecords()
    {
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([
            MakeMatch("m1", "0.9.1", "ranked", "p1", 1, "p1"),
            MakeMatch("m2", "test_patch_99", "ranked", "p1", 2, "p1")
        ]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        Assert.Equal(1, res.TotalMatches);
        Assert.DoesNotContain("test_patch_99", res.AvailablePatchVersions);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "N")]
    public async Task UTCID05_GetBalanceMetricsAsync_DeduplicatesMatchHistoryAndSkipsStoryMode()
    {
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([
            MakeMatch("m1", "0.9.1", "ranked", "p1", 1, "p1")
        ]);
        _historySvc.Setup(h => h.GetAllAsync()).ReturnsAsync([
            new MatchHistory
            {
                Id = "h1", MatchId = "m1", Status = "completed", Mode = "ranked", PatchVersion = "0.9.1",
                Result = new MatchResultData { WinnerId = "p1", AfterMatchTeamData = [new AfterMatchPlayerData { PlayerId = "p1", Units = [new UnitStatsData { UId = 1 }] }] }
            },
            new MatchHistory
            {
                Id = "h2", MatchId = "m-story", Status = "completed", Mode = "story", PatchVersion = "0.9.1",
                Result = new MatchResultData { WinnerId = "p1", AfterMatchTeamData = [new AfterMatchPlayerData { PlayerId = "p1", Units = [new UnitStatsData { UId = 2 }] }] }
            }
        ]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        Assert.Equal(1, res.TotalMatches);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "N")]
    public async Task UTCID06_GetBalanceMetricsAsync_FiltersByPatchAndMode()
    {
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([
            MakeMatch("m1", "0.9.0", "casual", "p1", 1, "p1"),
            MakeMatch("m2", "0.9.1", "ranked", "p1", 2, "p1")
        ]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto { PatchVersion = "0.9.1", Mode = "ranked" });

        Assert.Equal(1, res.TotalMatches);
        Assert.Equal(2, Assert.Single(res.Units).Id);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "B")]
    public async Task UTCID07_GetBalanceMetricsAsync_NoMatches_ReturnsEmptyZeroMetricsSafely()
    {
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        Assert.Equal(0, res.TotalMatches);
        Assert.Empty(res.Units);
        Assert.Contains("0.9.1", res.AvailablePatchVersions);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID08")]
    [Trait("Type", "N")]
    public async Task UTCID08_GetBalanceMetricsAsync_SinceLastUpdate_FiltersOutPreUpdateMatches()
    {
        var baselineUtc = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = "0.9.2",
            UpdatedAt = baselineUtc,
            BalanceWindowStartUtc = baselineUtc
        });

        var oldMatch = MakeMatch("m-old", "0.9.2", "ranked", "p1", 1, "p1", 200);
        oldMatch.CreatedAt = baselineUtc.AddHours(-2);
        var newMatch = MakeMatch("m-new", "0.9.2", "ranked", "p1", 2, "p1", 150);
        newMatch.CreatedAt = baselineUtc.AddHours(1);

        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([oldMatch, newMatch]);

        var res = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto
        {
            PatchVersion = "0.9.2",
            SinceLastUpdate = true
        });

        Assert.Equal("SINCE_LAST_UPDATE", res.WindowScope);
        Assert.Equal(baselineUtc, res.AppliedFromDate);
        Assert.Equal(1, res.TotalMatches);
        Assert.Equal(2, Assert.Single(res.Units).Id);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID09")]
    [Trait("Type", "B")]
    public async Task UTCID09_GetBalanceMetricsAsync_UntaggedLegacyHistoryBeforeBaseline_NotAttributedToCurrentPatch()
    {
        var baselineUtc = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = "0.9.2",
            UpdatedAt = baselineUtc,
            BalanceWindowStartUtc = baselineUtc
        });
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([]);
        _historySvc.Setup(h => h.GetAllAsync()).ReturnsAsync([
            new MatchHistory
            {
                Id = "h-old",
                MatchId = "m-legacy",
                Status = "completed",
                Mode = "ranked",
                PatchVersion = "",
                CompletedAt = baselineUtc.AddDays(-5),
                Result = new MatchResultData
                {
                    WinnerId = "p1",
                    AfterMatchTeamData = [new AfterMatchPlayerData { PlayerId = "p1", Units = [new UnitStatsData { UId = 1 }] }]
                }
            }
        ]);

        var resCurrent = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto { PatchVersion = "0.9.2" });
        Assert.Equal(0, resCurrent.TotalMatches);
        Assert.Contains("legacy", resCurrent.AvailablePatchVersions);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID10")]
    [Trait("Type", "N")]
    public async Task UTCID10_CreateSnapshotAsync_PersistsSnapshotAndOptionallyResetsBaseline()
    {
        var baselineUtc = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = "0.9.2",
            UpdatedAt = baselineUtc,
            BalanceWindowStartUtc = baselineUtc
        });
        _versionSvc.Setup(v => v.ResetBalanceWindowBaselineAsync(It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new GameVersionDto { LatestVersion = "0.9.2", BalanceWindowStartUtc = DateTime.UtcNow });

        var snapRepo = new Mock<IMongoRepository<BalanceVersionSnapshot>>();
        snapRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([]);
        BalanceVersionSnapshot? captured = null;
        snapRepo.Setup(r => r.CreateAsync(It.IsAny<BalanceVersionSnapshot>()))
            .Callback<BalanceVersionSnapshot>(s => { s.Id = "snap-001"; captured = s; })
            .Returns(Task.CompletedTask);

        var m1 = MakeMatch("m1", "0.9.2", "ranked", "p1", 1, "p1", 180);
        m1.CreatedAt = baselineUtc.AddHours(3);
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([m1]);

        var sut = new BalanceAnalyticsService(
            _telemetryRepo.Object, _historySvc.Object, _versionSvc.Object,
            _unitSvc.Object, _weaponSvc.Object, _trinketSvc.Object, _skillSvc.Object,
            snapRepo.Object);

        var created = await sut.CreateSnapshotAsync(new CreateBalanceSnapshotDto
        {
            PatchVersion = "0.9.2",
            Label = "v0.9.2 Pre-Hotfix",
            SinceLastUpdate = true,
            ResetBalanceBaseline = true
        }, "admin");

        Assert.NotNull(captured);
        Assert.Equal("v0.9.2 Pre-Hotfix", created.Label);
        Assert.Equal("HOTFIX_BASELINE", created.TriggerType);
        Assert.Equal(1, created.TotalMatches);
        Assert.Equal(1, created.OutlierCount); // 100% winrate => outlier
        _versionSvc.Verify(v => v.ResetBalanceWindowBaselineAsync(It.IsAny<string?>(), "admin"), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID11")]
    [Trait("Type", "N")]
    public async Task UTCID11_CompareAsync_SnapshotVsSnapshot_ComputesDeltasAndOutlierTransitions()
    {
        var baseSnap = new BalanceVersionSnapshot
        {
            Id = "snap-base",
            PatchVersion = "0.9.1",
            Label = "v0.9.1 Final",
            TotalMatches = 20,
            OutlierCount = 2,
            Units =
            [
                new BalanceMetricItemDto { Id = 1, Name = "Shadow", Category = "Unit", PickCount = 10, PickRate = 0.5, WinRate = 0.70, AvgDamage = 150, IsOutlier = true },
                new BalanceMetricItemDto { Id = 2, Name = "Vanguard", Category = "Unit", PickCount = 10, PickRate = 0.5, WinRate = 0.50, AvgDamage = 90, IsOutlier = false }
            ]
        };
        var targetSnap = new BalanceVersionSnapshot
        {
            Id = "snap-target",
            PatchVersion = "0.9.2",
            Label = "v0.9.2 Final",
            TotalMatches = 30,
            OutlierCount = 1,
            Units =
            [
                new BalanceMetricItemDto { Id = 1, Name = "Shadow", Category = "Unit", PickCount = 15, PickRate = 0.5, WinRate = 0.52, AvgDamage = 120, IsOutlier = false },
                new BalanceMetricItemDto { Id = 2, Name = "Vanguard", Category = "Unit", PickCount = 18, PickRate = 0.6, WinRate = 0.65, AvgDamage = 110, IsOutlier = true }
            ]
        };

        var snapRepo = new Mock<IMongoRepository<BalanceVersionSnapshot>>();
        snapRepo.Setup(r => r.GetByIdAsync("snap-base")).ReturnsAsync(baseSnap);
        snapRepo.Setup(r => r.GetByIdAsync("snap-target")).ReturnsAsync(targetSnap);

        var sut = new BalanceAnalyticsService(
            _telemetryRepo.Object, _historySvc.Object, _versionSvc.Object,
            _unitSvc.Object, _weaponSvc.Object, _trinketSvc.Object, _skillSvc.Object,
            snapRepo.Object);

        var cmp = await sut.CompareAsync("snap-base", "snap-target", targetLive: false);

        Assert.NotNull(cmp);
        Assert.Equal(1, cmp!.Summary.OutliersResolved);
        Assert.Equal(1, cmp.Summary.NewOutliers);
        Assert.Equal(0, cmp.Summary.OutliersPersisting);
        Assert.Equal(10, cmp.Summary.MatchVolumeDelta);

        var shadow = Assert.Single(cmp.Units, u => u.Id == 1);
        Assert.Equal("RESOLVED", shadow.OutlierStatus);
        Assert.Equal(-0.18, shadow.WinRateDelta);
        Assert.Equal(-30.0, shadow.AvgDamageDelta);

        var vanguard = Assert.Single(cmp.Units, u => u.Id == 2);
        Assert.Equal("NEW_OUTLIER", vanguard.OutlierStatus);
        Assert.Equal(0.15, vanguard.WinRateDelta);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID12")]
    [Trait("Type", "N")]
    public async Task UTCID12_CompareAsync_SnapshotVsLiveCurrent_UsesPostUpdateWindow()
    {
        var baselineUtc = new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = "0.9.2",
            UpdatedAt = baselineUtc,
            BalanceWindowStartUtc = baselineUtc
        });

        var baseSnap = new BalanceVersionSnapshot
        {
            Id = "snap-base",
            PatchVersion = "0.9.1",
            Label = "v0.9.1 Final",
            TotalMatches = 10,
            OutlierCount = 1,
            Units = [new BalanceMetricItemDto { Id = 1, Name = "Shadow", Category = "Unit", PickCount = 10, PickRate = 1.0, WinRate = 0.70, AvgDamage = 150, IsOutlier = true }]
        };

        var snapRepo = new Mock<IMongoRepository<BalanceVersionSnapshot>>();
        snapRepo.Setup(r => r.GetByIdAsync("snap-base")).ReturnsAsync(baseSnap);
        snapRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([baseSnap]);

        var m1 = MakeMatch("live1", "0.9.2", "ranked", "p1", 1, "p1", 110);
        m1.CreatedAt = baselineUtc.AddHours(2);
        var m2 = MakeMatch("live2", "0.9.2", "ranked", "p2", 1, "p1", 90);
        m2.CreatedAt = baselineUtc.AddHours(3);
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([m1, m2]);

        var sut = new BalanceAnalyticsService(
            _telemetryRepo.Object, _historySvc.Object, _versionSvc.Object,
            _unitSvc.Object, _weaponSvc.Object, _trinketSvc.Object, _skillSvc.Object,
            snapRepo.Object);

        var cmp = await sut.CompareAsync("snap-base", null, targetLive: true);

        Assert.NotNull(cmp);
        Assert.Equal("LIVE_CURRENT", cmp!.Target.Source);
        Assert.Equal("0.9.2", cmp.Target.PatchVersion);
        Assert.Equal(2, cmp.Target.TotalMatches);
        Assert.Equal(1, cmp.Summary.OutliersResolved);
        var shadow = Assert.Single(cmp.Units, u => u.Id == 1);
        Assert.Equal(0.5, shadow.TargetWinRate);
        Assert.Equal("RESOLVED", shadow.OutlierStatus);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID13")]
    [Trait("Type", "N")]
    public async Task UTCID13_GetBalanceMetricsAsync_OfficialReleaseTimeline_MapsHistoryByTimestamp()
    {
        var history = GameInventoryApi.Data.OfficialGameVersions.CreateDefaultHistory();
        var latest = history.Last();
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = latest.Version,
            UpdatedAt = latest.ReleasedAtUtc,
            BalanceWindowStartUtc = latest.ReleasedAtUtc,
            ReleaseHistory = history.OrderByDescending(h => h.ReleasedAtUtc).ToList()
        });
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([]);
        _historySvc.Setup(h => h.GetAllAsync()).ReturnsAsync([
            new MatchHistory
            {
                Id = "h-910", MatchId = "m-910", Status = "completed", Mode = "ranked",
                PatchVersion = "0.907", // stale tag from before config update
                CompletedAt = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc), // inside 0.910 (06/12 - 11/12)
                Result = new MatchResultData { WinnerId = "p1", AfterMatchTeamData = [new AfterMatchPlayerData { PlayerId = "p1", Units = [new UnitStatsData { UId = 1 }] }] }
            },
            new MatchHistory
            {
                Id = "h-912", MatchId = "m-912", Status = "completed", Mode = "ranked",
                PatchVersion = "0.912",
                CompletedAt = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc), // inside 0.912 (17/12+)
                Result = new MatchResultData { WinnerId = "p1", AfterMatchTeamData = [new AfterMatchPlayerData { PlayerId = "p1", Units = [new UnitStatsData { UId = 2 }] }] }
            }
        ]);

        var res910 = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto { PatchVersion = "0.910" });
        Assert.Equal("VERSION_WINDOW", res910.WindowScope);
        Assert.Equal(1, res910.TotalMatches);
        Assert.Equal(1, Assert.Single(res910.Units).Id);

        var res912 = await _sut.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto { PatchVersion = "0.912", SinceLastUpdate = true });
        Assert.Equal("SINCE_LAST_UPDATE", res912.WindowScope);
        Assert.Equal(1, res912.TotalMatches);
        Assert.Equal(2, Assert.Single(res912.Units).Id);
    }

    [Fact]
    [Trait("Function", "FN07")]
    [Trait("UTCID", "UTCID14")]
    [Trait("Type", "N")]
    public async Task UTCID14_BackfillOfficialVersionSnapshotsAsync_CreatesClosedVersionSnapshotsIdempotently()
    {
        var history = GameInventoryApi.Data.OfficialGameVersions.CreateDefaultHistory();
        var latest = history.Last();
        _versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = latest.Version,
            UpdatedAt = latest.ReleasedAtUtc,
            BalanceWindowStartUtc = latest.ReleasedAtUtc,
            ReleaseHistory = history.OrderByDescending(h => h.ReleasedAtUtc).ToList()
        });
        _telemetryRepo.Setup(r => r.GetAllAsync()).ReturnsAsync([]);
        _historySvc.Setup(h => h.GetAllAsync()).ReturnsAsync([]);

        var stored = new List<BalanceVersionSnapshot>();
        var snapRepo = new Mock<IMongoRepository<BalanceVersionSnapshot>>();
        snapRepo.Setup(r => r.GetAllAsync()).ReturnsAsync(() => stored.ToList());
        snapRepo.Setup(r => r.CreateAsync(It.IsAny<BalanceVersionSnapshot>()))
            .Callback<BalanceVersionSnapshot>(s => { s.Id = $"snap-{stored.Count + 1}"; stored.Add(s); })
            .Returns(Task.CompletedTask);

        var sut = new BalanceAnalyticsService(
            _telemetryRepo.Object, _historySvc.Object, _versionSvc.Object,
            _unitSvc.Object, _weaponSvc.Object, _trinketSvc.Object, _skillSvc.Object,
            snapRepo.Object);

        var firstRun = await sut.BackfillOfficialVersionSnapshotsAsync("admin");
        var secondRun = await sut.BackfillOfficialVersionSnapshotsAsync("admin");

        Assert.Equal(7, firstRun.Count); // 0.901, 0.906, 0.907, 0.908, 0.909, 0.910, 0.911 (0.912 is active)
        Assert.Equal(7, secondRun.Count); // idempotent: no duplicates
        Assert.DoesNotContain(firstRun, s => s.PatchVersion == "0.912");
        Assert.Contains(firstRun, s => s.PatchVersion == "0.911" && s.TriggerType == "BACKFILL_HISTORY");
    }
}
