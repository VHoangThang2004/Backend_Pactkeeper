using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

public class GameNotificationService : IGameNotificationService
{
    private readonly IMongoRepository<GameNotification> _repository;
    private readonly IMongoRepository<PlayerProfile>? _profileRepository;

    public GameNotificationService(IMongoRepository<GameNotification> repository)
    {
        _repository = repository;
    }

    public GameNotificationService(
        IMongoRepository<GameNotification> repository,
        IMongoRepository<PlayerProfile> profileRepository)
    {
        _repository = repository;
        _profileRepository = profileRepository;
    }

    public async Task<List<GameNotification>> GetPlayerGameNotificationsAsync(string playerId)
    {
        var now = DateTime.UtcNow;
        var list = await _repository.GetAllByFilterAsync(n =>
            n.PlayerId == playerId || n.PlayerId == null || n.PlayerId == "" || n.PlayerId == "*");

        var ordered = list
            .Where(n => n.ExpiresAt == null || n.ExpiresAt > now)
            .OrderByDescending(n => n.CreatedAt)
            .ToList();

        var profile = _profileRepository == null
            ? null
            : await _profileRepository.GetByFilterAsync(p => p.PlayerId == playerId);
        var claimed = profile?.ClaimedMaintenanceNotificationIds ?? [];
        foreach (var notification in ordered)
            notification.IsClaimed = notification.RewardGems <= 0
                || claimed.Contains(notification.Id);
        return ordered;
    }

    public async Task<bool> MarkAsReadAsync(string playerId, string notificationId)
    {
        var notif = await _repository.GetByIdAsync(notificationId);
        if (notif == null) return false;

        if (notif.PlayerId == playerId)
        {
            notif.Read = true;
            await _repository.UpdateAsync(notificationId, notif);
            return true;
        }

        if (string.IsNullOrEmpty(notif.PlayerId) || notif.PlayerId == "*")
        {
            if (!notif.ReadByPlayerIds.Contains(playerId))
            {
                notif.ReadByPlayerIds.Add(playerId);
                await _repository.UpdateAsync(notificationId, notif);
            }
            return true;
        }

        return false;
    }

    public async Task<bool> MarkAllAsReadAsync(string playerId)
    {
        var now = DateTime.UtcNow;
        var playerNotifs = await _repository.GetAllByFilterAsync(n =>
            n.PlayerId == playerId && !n.Read);

        foreach (var notif in playerNotifs.Where(n => n.ExpiresAt == null || n.ExpiresAt > now))
        {
            notif.Read = true;
            await _repository.UpdateAsync(notif.Id, notif);
        }

        var globalNotifs = await _repository.GetAllByFilterAsync(n =>
            (n.PlayerId == null || n.PlayerId == "" || n.PlayerId == "*")
            && !n.ReadByPlayerIds.Contains(playerId));

        foreach (var notif in globalNotifs.Where(n => n.ExpiresAt == null || n.ExpiresAt > now))
        {
            notif.ReadByPlayerIds.Add(playerId);
            await _repository.UpdateAsync(notif.Id, notif);
        }

        return true;
    }

    public async Task<GameNotification> CreateGameNotificationAsync(
        string? playerId,
        string type,
        string title,
        string message,
        DateTime? expiresAt = null,
        int rewardGems = 0,
        string? maintenanceCycleId = null)
    {
        if (!string.IsNullOrWhiteSpace(maintenanceCycleId) && !string.IsNullOrWhiteSpace(playerId))
        {
            var existing = await _repository.GetByFilterAsync(n =>
                n.PlayerId == playerId && n.MaintenanceCycleId == maintenanceCycleId);
            if (existing != null) return existing;
        }

        var notif = new GameNotification
        {
            PlayerId = playerId,
            Type = type,
            Title = title,
            Message = message,
            Read = false,
            ReadByPlayerIds = [],
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = expiresAt,
            RewardGems = Math.Max(0, rewardGems),
            MaintenanceCycleId = maintenanceCycleId
        };

        await _repository.CreateAsync(notif);
        return notif;
    }

    public async Task<ClaimMaintenanceRewardResult> ClaimMaintenanceRewardAsync(string playerId, string notificationId)
    {
        if (_profileRepository == null)
            throw new InvalidOperationException("Player profile repository is not configured for reward claims.");

        var notification = await _repository.GetByIdAsync(notificationId);
        if (notification == null || notification.PlayerId != playerId)
            return new(false, false, "Reward notification not found.");

        int gems = Math.Max(0, notification.RewardGems);
        if (gems == 0)
            return new(false, false, "This notification has no claimable reward.");

        var profileFilter = (System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>)(p =>
            p.PlayerId == playerId && !p.ClaimedMaintenanceNotificationIds.Contains(notificationId));
        var update = Builders<PlayerProfile>.Update
            .Inc(p => p.Gems, gems)
            .AddToSet(p => p.ClaimedMaintenanceNotificationIds, notificationId);

        var before = await _profileRepository.FindOneAndUpdateAsync(profileFilter, update);
        if (before == null)
        {
            var existingProfile = await _profileRepository.GetByFilterAsync(p => p.PlayerId == playerId);
            bool alreadyClaimed = existingProfile?.ClaimedMaintenanceNotificationIds.Contains(notificationId) == true;
            if (!alreadyClaimed)
                return new(false, false, "Player profile not found.");

            return new(true, true, "Reward already claimed.", gems, existingProfile!.Gems);
        }

        var updatedProfile = await _profileRepository.GetByFilterAsync(p => p.PlayerId == playerId);
        return new(true, false, "Reward claimed.", gems,
            updatedProfile?.Gems ?? before.Gems + gems);
    }
}
