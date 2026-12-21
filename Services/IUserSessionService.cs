using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IUserSessionService
{
    Task<User?> StartNewSessionAsync(string userId, DateTime loginAtUtc, string? loginIp = null, string? passwordHash = null);
    Task<bool> IsCurrentSessionAsync(string userId, int tokenVersion);
    Task<bool> RevokeSessionAsync(string userId, int tokenVersion);
    Task<int> RevokeAllPlayerSessionsAsync();
}
