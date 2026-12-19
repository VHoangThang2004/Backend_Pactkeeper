using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Moq;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-29: BalanceAnalyticsService (F-17; UC-07)
/// Tests win-rate/pick-rate aggregation, post-update window filtering, snapshots &amp; version comparison.
/// </summary>
public class FN29_BalanceAnalyticsServiceTests
{
    private static (BalanceAnalyticsService Service, InMemoryMongoRepository<MatchUnitTelemetry> TelemetryRepo, InMemoryMongoRepository<BalanceVersionSnapshot> SnapshotRepo)
        CreateSut(DateTime windowStartUtc)
    {
        var telemetryRepo = new InMemoryMongoRepository<MatchUnitTelemetry>();
        var snapshotRepo = new InMemoryMongoRepository<BalanceVersionSnapshot>();
        var auditRepo = new InMemoryMongoRepository<AdminAuditLog>();

        var historySvc = new Mock<IMatchHistoryService>();
        historySvc.Setup(h => h.GetAllAsync()).ReturnsAsync([]);

        var versionSvc = new Mock<IGameVersionService>();
        versionSvc.Setup(v => v.GetVersionConfigAsync()).ReturnsAsync(new GameVersionDto
        {
            LatestVersion = "0.911",
            UpdatedAt = windowStartUtc,
            BalanceWindowStartUtc = windowStartUtc,
            ReleaseHistory =
            [
                new GameVersionReleaseEntry { Version = "0.910", ReleasedAtUtc = windowStartUtc.AddDays(-7), EndedAtUtc = windowStartUtc },
                new GameVersionReleaseEntry { Version = "0.911", ReleasedAtUtc = windowStartUtc, EndedAtUtc = null }
            ]
        });

        var unitSvc = new Mock<IUnitDefinitionService>();
        unitSvc.Setup(u => u.GetAllAsync()).ReturnsAsync([
            new UnitDefinition { UId = 1, UnitName = "Assassin" },
            new UnitDefinition { UId = 2, UnitName = "Tank" }
        ]);
        var weaponSvc = new Mock<IWeaponDefinitionService>();
        weaponSvc.Setup(w => w.GetAllAsync()).ReturnsAsync([]);
        var trinketSvc = new Mock<ITrinketDefinitionService>();
        trinketSvc.Setup(t => t.GetAllAsync()).ReturnsAsync([]);
        var skillSvc = new Mock<ISkillDefinitionService>();
        skillSvc.Setup(s => s.GetAllAsync()).ReturnsAsync([]);

        var svc = new BalanceAnalyticsService(
            telemetryRepo, historySvc.Object, versionSvc.Object,
            unitSvc.Object, weaponSvc.Object, trinketSvc.Object, skillSvc.Object,
            snapshotRepo, auditRepo);

        return (svc, telemetryRepo, snapshotRepo);
    }

    private static MatchUnitTelemetry MatchEntry(string matchId, bool assassinWins, DateTime createdAt, string mode = "ranked") => new()
    {
        MatchId = matchId,
        Mode = mode,
        PatchVersion = "0.911",
        WinnerId = assassinWins ? "p1" : "p2",
        CreatedAt = createdAt,
        Units =
        [
            new UnitTelemetryItem { PlayerId = "p1", UnitUId = 1, DamageDealt = 12, Survived = assassinWins },
            new UnitTelemetryItem { PlayerId = "p2", UnitUId = 2, DamageDealt = 6, Survived = !assassinWins }
        ]
    };

    [Fact] // UTCID01 [N]
    public async Task UTCID01_GetBalanceMetrics_ComputesUnitWinRateAndPickRateAccurately()
    {
        var window = DateTime.UtcNow.AddDays(-1);
        var (svc, repo, _) = CreateSut(window);
        await repo.CreateAsync(MatchEntry("m1", assassinWins: true, window.AddHours(1)));
        await repo.CreateAsync(MatchEntry("m2", assassinWins: true, window.AddHours(2)));

        var res = await svc.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        Assert.Equal(2, res.TotalMatches);
        var assassin = res.Units.First(u => u.Id == 1);
        Assert.Equal(1.0, assassin.WinRate, 2);
        Assert.Equal(2, assassin.PickCount);
    }

    [Fact] // UTCID02 [B]
    public async Task UTCID02_GetBalanceMetrics_SinceLastUpdateExcludesOldPrePatchTelemetry()
    {
        var window = DateTime.UtcNow.AddDays(-1);
        var (svc, repo, _) = CreateSut(window);
        await repo.CreateAsync(MatchEntry("old-m", assassinWins: false, window.AddHours(-5)));
        await repo.CreateAsync(MatchEntry("new-m", assassinWins: true, window.AddHours(1)));

        var res = await svc.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto { SinceLastUpdate = true });

        Assert.Equal("SINCE_LAST_UPDATE", res.WindowScope);
        Assert.Equal(1, res.TotalMatches);
        Assert.Equal(1.0, res.Units.First(u => u.Id == 1).WinRate, 2);
    }

    [Fact] // UTCID03 [B]
    public async Task UTCID03_GetBalanceMetrics_EmptyTelemetry_ReturnsZeroMatchesSafely()
    {
        var (svc, _, _) = CreateSut(DateTime.UtcNow.AddDays(-1));

        var res = await svc.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto());

        Assert.Equal(0, res.TotalMatches);
        Assert.Empty(res.Units);
    }

    [Fact] // UTCID04 [N]
    public async Task UTCID04_GetBalanceMetrics_ModeFilterIsolatesRankedFromCasual()
    {
        var window = DateTime.UtcNow.AddDays(-1);
        var (svc, repo, _) = CreateSut(window);
        await repo.CreateAsync(MatchEntry("m1", assassinWins: true, window.AddHours(1), mode: "ranked"));
        await repo.CreateAsync(MatchEntry("m2", assassinWins: false, window.AddHours(2), mode: "random"));

        var res = await svc.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto { Mode = "ranked" });

        Assert.Equal(1, res.TotalMatches);
        Assert.Equal(1.0, res.Units.First(u => u.Id == 1).WinRate, 2);
    }

    [Fact] // UTCID05 [N]
    public async Task UTCID05_CreateSnapshot_PersistsSnapshotSummaryAndDetail()
    {
        var window = DateTime.UtcNow.AddDays(-1);
        var (svc, repo, snaps) = CreateSut(window);
        await repo.CreateAsync(MatchEntry("m1", assassinWins: true, window.AddHours(1)));

        var detail = await svc.CreateSnapshotAsync(new CreateBalanceSnapshotDto { PatchVersion = "0.911", Label = "Post-Patch Check" }, "admin");

        Assert.Equal("0.911", detail.PatchVersion);
        Assert.Equal(1, detail.TotalMatches);
        Assert.Single(await snaps.GetAllAsync());
    }

    [Fact] // UTCID06 [A]
    public async Task UTCID06_GetSnapshotById_NonExistentId_ReturnsNull()
    {
        var (svc, _, _) = CreateSut(DateTime.UtcNow.AddDays(-1));

        Assert.Null(await svc.GetSnapshotByIdAsync("000000000000000000000000"));
    }

    [Fact] // UTCID07 [N]
    public async Task UTCID07_CompareAsync_TwoSnapshots_CalculatesWinRateDeltaCorrectly()
    {
        var window = DateTime.UtcNow.AddDays(-1);
        var (svc, _, snaps) = CreateSut(window);
        var sA = new BalanceVersionSnapshot
        {
            Id = "snap-a",
            PatchVersion = "0.910",
            Label = "v0.910",
            TotalMatches = 10,
            Units = [new BalanceMetricItemDto { Id = 1, Name = "Assassin", Category = "Unit", TotalMatches = 10, PickCount = 10, WinCount = 4, WinRate = 0.40, PickRate = 1.0 }]
        };
        var sB = new BalanceVersionSnapshot
        {
            Id = "snap-b",
            PatchVersion = "0.911",
            Label = "v0.911",
            TotalMatches = 10,
            Units = [new BalanceMetricItemDto { Id = 1, Name = "Assassin", Category = "Unit", TotalMatches = 10, PickCount = 10, WinCount = 7, WinRate = 0.70, PickRate = 1.0 }]
        };
        await snaps.CreateAsync(sA);
        await snaps.CreateAsync(sB);

        var cmp = await svc.CompareAsync("snap-a", "snap-b", false, null);

        Assert.NotNull(cmp);
        var delta = cmp!.Units.First(d => d.Id == 1);
        Assert.Equal(0.30, delta.WinRateDelta, 2);
    }

    [Fact] // UTCID08 [A]
    public async Task UTCID08_CompareAsync_MissingBaselineSnapshot_ReturnsNull()
    {
        var (svc, _, _) = CreateSut(DateTime.UtcNow.AddDays(-1));

        var cmp = await svc.CompareAsync("missing-a", "missing-b", false, null);

        Assert.Null(cmp);
    }

    [Fact] // UTCID09 [N]
    public async Task UTCID09_DeleteSnapshot_ExistingSnapshot_ReturnsTrueAndRemovesRecord()
    {
        var (svc, _, snaps) = CreateSut(DateTime.UtcNow.AddDays(-1));
        await snaps.CreateAsync(new BalanceVersionSnapshot { Id = "snap-del", PatchVersion = "0.911", Label = "Temp" });

        var deleted = await svc.DeleteSnapshotAsync("snap-del", "admin");

        Assert.True(deleted);
        Assert.Empty(await snaps.GetAllAsync());
    }
}
