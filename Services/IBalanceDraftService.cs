using GameInventoryApi.DTOs;
using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IBalanceDraftService
{
    Task<BalancePatchDraft?> GetActiveDraftAsync();
    Task<List<BalancePatchDraft>> GetDraftHistoryAsync();
    Task<BalancePatchDraft> UpsertDraftItemAsync(UpsertBalanceDraftItemDto dto, string? adminUsername);
    Task<BalancePatchDraft?> RemoveDraftItemAsync(string draftId, string itemId, string? adminUsername);
    Task<BalancePatchDraft?> DiscardDraftAsync(string draftId, string? adminUsername);
    Task<int> ApplyDraftToLiveDefinitionsAsync(string draftId, string maintenanceCycleId, string? adminUsername);
}
