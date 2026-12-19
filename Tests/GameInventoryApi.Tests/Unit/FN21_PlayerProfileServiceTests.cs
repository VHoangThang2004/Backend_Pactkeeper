using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-21: PlayerProfileService (F-11; BR-03, BR-04, BR-06, BR-22)
/// Tests class-locked weapon equipping, trinket swapping, and 5-copy duplicate reward compensation.
/// </summary>
public class FN21_PlayerProfileServiceTests
{
    private static (PlayerProfileService Service, InMemoryMongoRepository<PlayerProfile> Profiles) CreateSut()
    {
        var profiles = new InMemoryMongoRepository<PlayerProfile>();
        var units = new InMemoryMongoRepository<UnitDefinition>([
            new UnitDefinition { UId = 1, UnitName = "Assassin", ClassIds = [1], GivenAtRegister = true }
        ]);
        var weapons = new InMemoryMongoRepository<WeaponDefinition>([
            new WeaponDefinition { WeaponId = 1, Name = "Basic Dagger", ClassId = 1, GivenAtRegister = true },
            new WeaponDefinition { WeaponId = 2, Name = "Basic Shield", ClassId = 2, GivenAtRegister = true }
        ]);
        var trinkets = new InMemoryMongoRepository<TrinketDefinition>([
            new TrinketDefinition { TrinketId = 1, Name = "Leather Boots", GivenAtRegister = true }
        ]);
        var classes = new InMemoryMongoRepository<ClassDefinition>([
            new ClassDefinition { ClassId = 1, Name = "Assassin", MovementSkillId = 1001, ClassSkillId = 3001 },
            new ClassDefinition { ClassId = 2, Name = "Tank", MovementSkillId = 1002, ClassSkillId = 3002 }
        ]);

        return (new PlayerProfileService(profiles, units, weapons, trinkets, classes), profiles);
    }

    [Fact] // UTCID01 [N] -> TC-143
    public async Task UTCID01_UpdateUnitWeapon_MatchingClass_EquipsWeaponSuccessfully()
    {
        var (svc, profiles) = CreateSut();
        await profiles.CreateAsync(new PlayerProfile
        {
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnitDefinitionUId = 1, UnlockedClassIds = [1] }],
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w1", WeaponDefinitionId = 1 }]
        });

        var (ok, err) = await svc.UpdateUnitWeaponAsync("p1", "u1", "w1");

        Assert.True(ok);
        Assert.Null(err);
        var saved = await profiles.GetByFilterAsync(p => p.PlayerId == "p1");
        Assert.Equal("w1", saved!.OwnedUnits[0].EquippedOwnedWeaponId);
    }

    [Fact] // UTCID02 [A] -> TC-145
    public async Task UTCID02_UpdateUnitWeapon_MismatchedClass_RejectsEquip()
    {
        var (svc, profiles) = CreateSut();
        await profiles.CreateAsync(new PlayerProfile
        {
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnitDefinitionUId = 1, UnlockedClassIds = [1] }],
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w2", WeaponDefinitionId = 2 }]
        });

        var (ok, err) = await svc.UpdateUnitWeaponAsync("p1", "u1", "w2");

        Assert.False(ok);
        Assert.Contains("not unlocked", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID03 [A]
    public async Task UTCID03_UpdateUnitWeapon_UnownedWeaponId_ReturnsError()
    {
        var (svc, profiles) = CreateSut();
        await profiles.CreateAsync(new PlayerProfile
        {
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnitDefinitionUId = 1, UnlockedClassIds = [1] }]
        });

        var (ok, err) = await svc.UpdateUnitWeaponAsync("p1", "u1", "missing-weapon");

        Assert.False(ok);
        Assert.Equal("Weapon not owned.", err);
    }

    [Fact] // UTCID04 [N]
    public async Task UTCID04_UpdateUnitWeapon_EmptyWeaponId_UnequipsCleanly()
    {
        var (svc, profiles) = CreateSut();
        await profiles.CreateAsync(new PlayerProfile
        {
            PlayerId = "p1",
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u1", UnitDefinitionUId = 1, UnlockedClassIds = [1], EquippedOwnedWeaponId = "w1" }],
            OwnedWeapons = [new OwnedWeapon { OwnedWeaponId = "w1", WeaponDefinitionId = 1 }]
        });

        var (ok, _) = await svc.UpdateUnitWeaponAsync("p1", "u1", "");

        Assert.True(ok);
        var saved = await profiles.GetByFilterAsync(p => p.PlayerId == "p1");
        Assert.Equal(string.Empty, saved!.OwnedUnits[0].EquippedOwnedWeaponId);
    }

    [Fact] // UTCID05 [N]
    public async Task UTCID05_UpdateUnitTrinket_TransfersTrinketFromPreviousOwnerUnit()
    {
        var (svc, profiles) = CreateSut();
        await profiles.CreateAsync(new PlayerProfile
        {
            PlayerId = "p1",
            OwnedUnits =
            [
                new OwnedUnit { OwnedUnitId = "u1", UnitDefinitionUId = 1, EquippedOwnedTrinketId = "t1" },
                new OwnedUnit { OwnedUnitId = "u2", UnitDefinitionUId = 2 }
            ],
            OwnedTrinkets = [new OwnedTrinket { OwnedTrinketId = "t1", TrinketDefinitionId = 1 }]
        });

        var (ok, _) = await svc.UpdateUnitTrinketAsync("p1", "u2", "t1");

        Assert.True(ok);
        var saved = await profiles.GetByFilterAsync(p => p.PlayerId == "p1");
        Assert.Equal(string.Empty, saved!.OwnedUnits[0].EquippedOwnedTrinketId);
        Assert.Equal("t1", saved.OwnedUnits[1].EquippedOwnedTrinketId);
    }

    [Fact] // UTCID06 [N]
    public void UTCID06_ApplyReward_FirstWeaponCopy_AddsToInventoryWithNoCompensation()
    {
        var profile = new PlayerProfile { Gems = 100 };

        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, rewardTier: 2);

        Assert.False(isDup);
        Assert.Equal(0, comp);
        Assert.Single(profile.OwnedWeapons);
        Assert.Equal(100, profile.Gems);
    }

    [Fact] // UTCID07 [B] -> TC-144
    public void UTCID07_ApplyReward_FifthWeaponCopy_AllowedAtCapWithZeroCompensation()
    {
        var profile = new PlayerProfile { Gems = 100 };
        for (int i = 0; i < 4; i++)
            profile.OwnedWeapons.Add(new OwnedWeapon { OwnedWeaponId = $"w-{i}", WeaponDefinitionId = 7 });

        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, rewardTier: 2);

        Assert.True(isDup);
        Assert.Equal(0, comp);
        Assert.Equal(5, profile.OwnedWeapons.Count);
    }

    [Fact] // UTCID08 [B]
    public void UTCID08_ApplyReward_SixthWeaponCopyExceedsCap_ConvertsToTier2Gems80()
    {
        var profile = new PlayerProfile { Gems = 100 };
        for (int i = 0; i < 5; i++)
            profile.OwnedWeapons.Add(new OwnedWeapon { OwnedWeaponId = $"w-{i}", WeaponDefinitionId = 7 });

        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Weapon, DefinitionId = 7 }, rewardTier: 2);

        Assert.True(isDup);
        Assert.Equal(80, comp);
        Assert.Equal(5, profile.OwnedWeapons.Count);
        Assert.Equal(180, profile.Gems);
    }

    [Fact] // UTCID09 [B]
    public void UTCID09_ApplyReward_SixthTrinketCopyExceedsCap_ConvertsToTier1Gems30()
    {
        var profile = new PlayerProfile { Gems = 50 };
        for (int i = 0; i < 5; i++)
            profile.OwnedTrinkets.Add(new OwnedTrinket { OwnedTrinketId = $"t-{i}", TrinketDefinitionId = 5 });

        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Trinket, DefinitionId = 5 }, rewardTier: 1);

        Assert.True(isDup);
        Assert.Equal(30, comp);
        Assert.Equal(80, profile.Gems);
    }

    [Fact] // UTCID10 [B]
    public void UTCID10_ApplyReward_DuplicateUnitSameClass_ConvertsToTier3Gems150()
    {
        var profile = new PlayerProfile
        {
            Gems = 0,
            OwnedUnits = [new OwnedUnit { OwnedUnitId = "u6", UnitDefinitionUId = 6, UnlockedClassIds = [6] }]
        };

        var (isDup, comp) = PlayerProfileService.ApplyReward(profile, new Reward { Type = RewardType.Unit, DefinitionId = 6, ClassId = 6 }, rewardTier: 3);

        Assert.True(isDup);
        Assert.Equal(150, comp);
        Assert.Equal(150, profile.Gems);
    }
}
