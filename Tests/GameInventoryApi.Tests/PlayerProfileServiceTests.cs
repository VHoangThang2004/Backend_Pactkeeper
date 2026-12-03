using System.Linq.Expressions;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

public class PlayerProfileServiceTests
{
    private readonly Mock<IMongoRepository<PlayerProfile>> _profileRepo = new();
    private readonly Mock<IMongoRepository<UnitDefinition>> _unitRepo = new();
    private readonly Mock<IMongoRepository<WeaponDefinition>> _weaponRepo = new();
    private readonly Mock<IMongoRepository<TrinketDefinition>> _trinketRepo = new();
    private readonly Mock<IMongoRepository<ClassDefinition>> _classRepo = new();
    private readonly PlayerProfileService _sut;

    public PlayerProfileServiceTests()
    {
        _sut = new PlayerProfileService(
            _profileRepo.Object, _unitRepo.Object, _weaponRepo.Object, _trinketRepo.Object, _classRepo.Object);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public async Task UTCID01_UpdateUnitWeaponAsync_ValidClassWeapon_EquipsSuccessfully()
    {
        var profile = new PlayerProfile
        {
            Id = "prof-1",
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnlockedClassIds = [1] }],
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w1", WeaponDefinitionId = 10 }]
        };
        _profileRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);
        _weaponRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<WeaponDefinition, bool>>>()))
            .ReturnsAsync(new WeaponDefinition { WeaponId = 10, ClassId = 1 });

        var (ok, err) = await _sut.UpdateUnitWeaponAsync("p1", "u1", "w1");

        Assert.True(ok);
        Assert.Null(err);
        Assert.Equal("w1", profile.OwnedUnits[0].EquippedOwnedWeaponId);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "N")]
    public async Task UTCID02_UpdateUnitWeaponAsync_EquippedOnAnotherUnit_TransfersWeaponCleanly()
    {
        var profile = new PlayerProfile
        {
            Id = "prof-1",
            PlayerId = "p1",
            OwnedUnits =
            [
                new OwnedUnit { OwnedUnitId = "u1", UnlockedClassIds = [1], EquippedOwnedWeaponId = "w1" },
                new OwnedUnit { OwnedUnitId = "u2", UnlockedClassIds = [1], EquippedOwnedWeaponId = "" }
            ],
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w1", WeaponDefinitionId = 10 }]
        };
        _profileRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);
        _weaponRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<WeaponDefinition, bool>>>()))
            .ReturnsAsync(new WeaponDefinition { WeaponId = 10, ClassId = 1 });

        var (ok, err) = await _sut.UpdateUnitWeaponAsync("p1", "u2", "w1");

        Assert.True(ok);
        Assert.Equal(string.Empty, profile.OwnedUnits[0].EquippedOwnedWeaponId);
        Assert.Equal("w1", profile.OwnedUnits[1].EquippedOwnedWeaponId);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public async Task UTCID03_UpdateUnitWeaponAsync_EmptyWeaponId_UnequipsCurrentWeapon()
    {
        var profile = new PlayerProfile
        {
            Id = "prof-1",
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnlockedClassIds = [1], EquippedOwnedWeaponId = "w1" }]
        };
        _profileRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (ok, err) = await _sut.UpdateUnitWeaponAsync("p1", "u1", "");

        Assert.True(ok);
        Assert.Equal(string.Empty, profile.OwnedUnits[0].EquippedOwnedWeaponId);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "A")]
    public async Task UTCID04_UpdateUnitWeaponAsync_WrongClassWeapon_RejectsPerBR04()
    {
        var profile = new PlayerProfile
        {
            Id = "prof-1",
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnlockedClassIds = [1] }],
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w4", WeaponDefinitionId = 40 }]
        };
        _profileRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);
        _weaponRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<WeaponDefinition, bool>>>()))
            .ReturnsAsync(new WeaponDefinition { WeaponId = 40, ClassId = 4 });

        var (ok, err) = await _sut.UpdateUnitWeaponAsync("p1", "u1", "w4");

        Assert.False(ok);
        Assert.Contains("not unlocked", err);
        _profileRepo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<PlayerProfile>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "A")]
    public async Task UTCID05_UpdateUnitWeaponAsync_UnownedWeapon_ReturnsError()
    {
        var profile = new PlayerProfile
        {
            Id = "prof-1",
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnlockedClassIds = [1] }],
            OwnedWeapons = []
        };
        _profileRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PlayerProfile, bool>>>())).ReturnsAsync(profile);

        var (ok, err) = await _sut.UpdateUnitWeaponAsync("p1", "u1", "missing-weapon");

        Assert.False(ok);
        Assert.Equal("Weapon not owned.", err);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "N")]
    public void UTCID06_ApplyReward_NewUnit_AddsUnitWithPreEquippedClassSkills()
    {
        var profile = new PlayerProfile();
        var reward = new Reward { Type = RewardType.Unit, DefinitionId = 6, ClassId = 6, Amount = 1 };

        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, reward, rewardTier: 3);

        Assert.False(isDup);
        Assert.Equal(0, comp);
        var added = Assert.Single(profile.OwnedUnits);
        Assert.Equal(1006, added.EquippedMovementSkillId);
        Assert.Equal(3006, added.EquippedClassSkillId);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "N")]
    public void UTCID07_ApplyReward_DuplicateItemsByTier_AwardsCompensationGems()
    {
        var profile = new PlayerProfile
        {
            Gems = 0,
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w1", WeaponDefinitionId = 10 }],
            OwnedTrinkets = [new OwnedTrinket { OwnedTrinketId = "t1", TrinketDefinitionId = 20 }],
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnitDefinitionUId = 6, UnlockedClassIds = [6] }]
        };

        var r1 = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Weapon, DefinitionId = 10 }, rewardTier: 1);
        var r2 = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Trinket, DefinitionId = 20 }, rewardTier: 2);
        var r3 = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Unit, DefinitionId = 6, ClassId = 6 }, rewardTier: 3);

        Assert.Equal((true, 30), r1);
        Assert.Equal((true, 80), r2);
        Assert.Equal((true, 150), r3);
        Assert.Equal(260, profile.Gems);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID08")]
    [Trait("Type", "N")]
    public void UTCID08_ApplyReward_GemsReward_IncreasesBalanceDirectly()
    {
        var profile = new PlayerProfile { Gems = 100 };
        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Gems, Amount = 250 });

        Assert.False(isDup);
        Assert.Equal(0, comp);
        Assert.Equal(350, profile.Gems);
    }

    [Fact]
    [Trait("Function", "FN06")]
    [Trait("UTCID", "UTCID09")]
    [Trait("Type", "A")]
    public async Task UTCID09_SetAvatarAsync_NegativeAvatarId_ReturnsError()
    {
        var (ok, err) = await _sut.SetAvatarAsync("p1", -1);

        Assert.False(ok);
        Assert.Equal("Invalid avatar.", err);
    }
}
