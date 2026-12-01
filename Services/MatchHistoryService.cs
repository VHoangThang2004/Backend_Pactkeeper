using GameInventoryApi.Models;
using GameInventoryApi.Repositories;

namespace GameInventoryApi.Services;

public class MatchHistoryService : IMatchHistoryService
{
    private readonly IMongoRepository<MatchHistory> _repository;
    private readonly IGameVersionService _gameVersionService;

    public MatchHistoryService(
        IMongoRepository<MatchHistory> repository,
        IGameVersionService gameVersionService)
    {
        _repository = repository;
        _gameVersionService = gameVersionService;
    }

    public async Task<MatchHistory> ArchiveAsync(MatchSession match)
    {
        var existing = await GetByMatchIdAsync(match.MatchId);
        if (existing != null)
        {
            return existing;
        }

        var versionConfig = await _gameVersionService.GetVersionConfigAsync();
        string patchVersion = string.IsNullOrWhiteSpace(versionConfig?.LatestVersion)
            ? "1.0.0"
            : versionConfig.LatestVersion.Trim();

        var history = new MatchHistory
        {
            MatchId = match.MatchId,
            Player1Id = match.Player1Id,
            Player2Id = match.Player2Id,
            ServerIp = match.ServerIp,
            ServerPort = match.ServerPort,
            Mode = match.Mode,
            MapId = match.MapId,
            PatchVersion = patchVersion,
            Status = match.Status,
            Result = match.Result,
            CreatedAt = match.CreatedAt
        };
        await _repository.CreateAsync(history);
        return history;
    }

    public Task<List<MatchHistory>> GetByPlayerIdAsync(string playerId)
        => _repository.GetAllByFilterAsync(h =>
            h.Player1Id == playerId || h.Player2Id == playerId);

    public Task<MatchHistory?> GetByMatchIdAsync(string matchId)
        => _repository.GetByFilterAsync(h => h.MatchId == matchId);

    public Task<List<MatchHistory>> GetAllAsync() => _repository.GetAllAsync();
}