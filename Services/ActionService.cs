using GameInventoryApi.Repositories;
using Action = GameInventoryApi.Models.Action;

namespace GameInventoryApi.Services;

public class ActionService(
    IMongoRepository<Action> repository,
    IRewardEvaluationService rewardEvaluationService) : IActionService
{
    public async Task<Action> LogActionAsync(string playerId, string actionType, string referenceId, Dictionary<string, object> facts)
    {
        var action = new Action
        {
            PlayerId = playerId,
            ActionType = actionType,
            ReferenceId = referenceId,
            Facts = facts,
            Timestamp = DateTime.UtcNow,
        };
        await repository.CreateAsync(action);

        await rewardEvaluationService.EvaluateAsync(action);

        return action;
    }

    public async Task<List<Action>> GetRecentByPlayerIdAsync(string playerId, int limit = 30, string? actionType = null)
    {
        var safeLimit = Math.Clamp(limit, 1, 100);
        var list = string.IsNullOrWhiteSpace(actionType)
            ? await repository.GetAllByFilterAsync(a => a.PlayerId == playerId)
            : await repository.GetAllByFilterAsync(a => a.PlayerId == playerId && a.ActionType == actionType);

        return list
            .OrderByDescending(a => a.Timestamp)
            .Take(safeLimit)
            .ToList();
    }
}
