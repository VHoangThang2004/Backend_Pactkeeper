using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using MongoDB.Driver;
using MongoDB.Bson;

namespace GameInventoryApi.Services;

public sealed class UserSessionService(IMongoRepository<User> userRepository) : IUserSessionService
{
    private readonly IMongoRepository<User> _userRepository = userRepository;

    public async Task<User?> StartNewSessionAsync(string userId, DateTime loginAtUtc, string? loginIp = null, string? passwordHash = null)
    {
        // FindOneAndUpdate returns the pre-update document. The increment itself is atomic,
        // so concurrent logins receive distinct versions and only the last version stays valid.
        var update = Builders<User>.Update
            .Inc(user => user.TokenVersion, 1)
            .Set(user => user.LastLoginAt, loginAtUtc);
        if (!string.IsNullOrWhiteSpace(loginIp))
            update = update.Set(user => user.LastLoginIp, loginIp);
        if (!string.IsNullOrWhiteSpace(passwordHash))
            update = update.Set(user => user.PasswordHash, passwordHash);

        var previous = await _userRepository.FindOneAndUpdateAsync(
            user => user.Id == userId,
            update);

        if (previous == null) return null;
        previous.TokenVersion++;
        return previous;
    }

    public async Task<bool> IsCurrentSessionAsync(string userId, int tokenVersion)
    {
        if (!ObjectId.TryParse(userId, out _)) return false;
        var user = await _userRepository.GetByIdAsync(userId);
        return user != null && user.TokenVersion == tokenVersion;
    }

    public async Task<bool> RevokeSessionAsync(string userId, int tokenVersion)
    {
        if (!ObjectId.TryParse(userId, out _)) return false;
        // A delayed logout from an older device must not revoke a newer login.
        var revoked = await _userRepository.FindOneAndUpdateAsync(
            user => user.Id == userId && user.TokenVersion == tokenVersion,
            Builders<User>.Update.Inc(user => user.TokenVersion, 1));
        return revoked != null;
    }

    public async Task<int> RevokeAllPlayerSessionsAsync()
    {
        // Only revoke Player accounts so Admin / Moderator / Technical Support / Server sessions remain active during maintenance.
        var allUsers = await _userRepository.GetAllAsync();
        var players = allUsers
            .Where(u => string.Equals(u.Role, "Player", StringComparison.OrdinalIgnoreCase))
            .ToList();

        int revokedCount = 0;
        var update = Builders<User>.Update.Inc(user => user.TokenVersion, 1);

        foreach (var player in players)
        {
            if (string.IsNullOrEmpty(player.Id)) continue;
            var updated = await _userRepository.FindOneAndUpdateAsync(
                u => u.Id == player.Id,
                update);
            if (updated != null)
            {
                revokedCount++;
            }
        }

        return revokedCount;
    }
}
