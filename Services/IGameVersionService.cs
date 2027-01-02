using GameInventoryApi.DTOs;

namespace GameInventoryApi.Services;

public interface IGameVersionService
{
    Task<GameVersionDto> GetVersionConfigAsync();
    Task<VersionCheckResultDto> CheckClientVersionAsync(string? clientVersion);
    Task<GameVersionDto> UpdateVersionConfigAsync(UpdateGameVersionDto dto, string? adminUsername);
    Task<GameVersionDto> ResetBalanceWindowBaselineAsync(string? note, string? adminUsername);
}
