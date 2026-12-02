using GameInventoryApi.DTOs;

namespace GameInventoryApi.Services;

public interface IGameEventService
{
    Task RecordDailyLoginAsync(string playerId);
    Task<PlayerEventsOverviewDto> GetPlayerEventsOverviewAsync(string playerId);
    Task<EventActionResultDto> ClaimLoginDayAsync(string playerId, int day);
    Task<EventActionResultDto> ClaimAscensionRewardAsync(string playerId, int requiredLevel);
    Task<EventActionResultDto> RecordWebsiteVisitAsync(string playerId);
    Task<EventActionResultDto> ClaimWebsiteRewardAsync(string playerId);
    Task<int> TryConsumeX2FirstTopUpBonusAsync(string playerId, string? topUpPackId, int baseGemsAmount);

    Task<List<AdminEventConfigDto>> GetAdminEventConfigsAsync();
    Task<(bool Success, string? Error, AdminEventConfigDto? Config)> ActivateEventAsync(
        string eventKey,
        int? durationDays = null,
        bool resetCycle = true);
    Task<(bool Success, string? Error, AdminEventConfigDto? Config)> DeactivateEventAsync(string eventKey);
}
