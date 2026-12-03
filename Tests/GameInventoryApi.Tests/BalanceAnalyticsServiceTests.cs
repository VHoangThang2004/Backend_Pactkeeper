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
}
