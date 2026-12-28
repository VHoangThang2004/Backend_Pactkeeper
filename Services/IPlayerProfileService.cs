using System.Linq.Expressions;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IPlayerProfileService
{
    Task<PlayerProfile?> GetByFilterAsync(Expression<Func<PlayerProfile, bool>> filter);
    Task UpdateAsync(string id, PlayerProfile profile);
    Task CreateAsync(string playerId, PlayerProfile profile);
    Task CreateInitialProfileAsync(string playerId, string username);

    Task<(bool Success, string? Error)> UpdateUnitMovementSkillAsync(string playerId, string ownedUnitId, int skillId);
    Task<(bool Success, string? Error)> UpdateUnitClassSkillAsync(string playerId, string ownedUnitId, int skillId);
    Task<(bool Success, string? Error)> UpdateUnitWeaponAsync(string playerId, string ownedUnitId, string? ownedWeaponId);
    Task<(bool Success, string? Error)> UpdateUnitTrinketAsync(string playerId, string ownedUnitId, string? ownedTrinketId); Task<List<OwnedWeaponResultDto>> GetOwnedWeaponsByClassIdsAsync(string playerId, List<int> classIds);

    Task<PlayerLoadoutDataDto?> GetLoadoutDataAsync(string playerId, List<int> uIds);
    Task<List<UnitConfigDto>> GetAllUnitConfigsAsync(string playerId);
    Task<List<OwnedWeaponResultDto>> GetAllOwnedWeaponsAsync(string playerId);
    Task<List<OwnedTrinketResultDto>> GetAllOwnedTrinketsAsync(string playerId);
    Task<UnitConfigDto?> GetUnitConfigAsync(string playerId, string ownedUnitId);
    Task AddGemsAsync(string playerId, int gems);
    Task<(int ExpAdded, int OldLevel, int NewLevel, int CurrentExp)> AddExperienceAsync(string playerId, int expAmount);
    Task GrantItemsAsync(string playerId, List<int> unitDefIds, List<int> weaponDefIds, List<int> trinketDefIds);
    Task<bool> SetOnboardingStageAsync(string playerId, string stage);
    Task<(bool Success, string? Error)> SetAvatarAsync(string playerId, int avatarId);
    Task<(bool Success, string? Error)> SetSignatureAsync(string playerId, string? signature);
    Task<(bool Success, string? Error)> SetRepresentativeAsync(string playerId, int unitId);
    Task<bool> TryGrantTutorialGachaGemsOnceAsync(string playerId, int gemsAmount);
}
