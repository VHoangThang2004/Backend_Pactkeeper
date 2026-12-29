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

        // Collapse legacy scheduled notice + 24h/15m reminders for the same maintenance title.
        var oldMaintenanceNotices = ordered
            .Where(n => (string.IsNullOrEmpty(n.PlayerId) || n.PlayerId == "*")
                && string.Equals(n.Type, "Maintenance", StringComparison.OrdinalIgnoreCase))
            .GroupBy(n => GetMaintenanceNoticeKey(n.Title));
        var duplicateMaintenanceIds = new HashSet<string>();
        foreach (var group in oldMaintenanceNotices)
        {
            var chronological = group.OrderBy(n => n.CreatedAt).ToList();
            int start = 0;
            while (start < chronological.Count)
            {
                int end = start;
                while (end + 1 < chronological.Count
                    && chronological[end + 1].CreatedAt - chronological[start].CreatedAt <= TimeSpan.FromHours(48))
                {
                    end++;
                }

                for (int i = start; i < end; i++)
                    duplicateMaintenanceIds.Add(chronological[i].Id);
                start = end + 1;
            }
        }
        if (duplicateMaintenanceIds.Count > 0)
            ordered.RemoveAll(n => duplicateMaintenanceIds.Contains(n.Id));

        // After collapsing: deleting the newest notice must not bring back an older copy of it
        ordered.RemoveAll(n => n.HiddenByPlayerIds?.Contains(playerId) == true);

        var profile = _profileRepository == null
            ? null
            : await _profileRepository.GetByFilterAsync(p => p.PlayerId == playerId);
        var claimed = profile?.ClaimedMaintenanceNotificationIds ?? [];
        foreach (var notification in ordered)
            notification.IsClaimed = notification.RewardGems <= 0
                || notification.RewardClaimed
                || claimed.Contains(notification.Id);
        return ordered;
    }

    private static string GetMaintenanceNoticeKey(string? title)
    {
        string value = (title ?? string.Empty).Trim();
        string[] suffixes = { " (In 15 Minutes)", " (In 24 Hours)" };
        foreach (var suffix in suffixes)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return value[..^suffix.Length].Trim();
        }
        return value;
    }

    public async Task<bool> MarkAsReadAsync(string playerId, string notificationId)
    {
        var notif = await _repository.GetByIdAsync(notificationId);
        if (notif == null) return false;

        if (notif.PlayerId == playerId)
        {
            await SetReadAsync(notificationId);
            return true;
        }

        if (string.IsNullOrEmpty(notif.PlayerId) || notif.PlayerId == "*")
        {
            notif.ReadByPlayerIds ??= [];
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
            await SetReadAsync(notif.Id);
        }

        var globalNotifs = await _repository.GetAllByFilterAsync(n =>
            (n.PlayerId == null || n.PlayerId == "" || n.PlayerId == "*")
            && !n.ReadByPlayerIds.Contains(playerId));

        foreach (var notif in globalNotifs.Where(n => n.ExpiresAt == null || n.ExpiresAt > now))
        {
            notif.ReadByPlayerIds ??= [];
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

    // Only this one field: saving the whole mail could undo a claim made at the same moment
    private Task SetReadAsync(string id) => _repository.FindOneAndUpdateAsync(
        n => n.Id == id, Builders<GameNotification>.Update.Set(n => n.Read, true));

    private async Task<ClaimMaintenanceRewardResult> ClaimQuestMailAsync(string playerId, string id, int gems)
    {
        var claimed = await _repository.FindOneAndUpdateAsync(n => n.Id == id && !n.RewardClaimed,
            Builders<GameNotification>.Update.Set(n => n.RewardClaimed, true));

        if (claimed != null)
        {
            PlayerProfile? paid = null;
            try
            {
                paid = await _profileRepository!.FindOneAndUpdateAsync(p => p.PlayerId == playerId,
                    Builders<PlayerProfile>.Update.Inc(p => p.Gems, gems));
            }
            finally
            {
                if (paid == null) // not paid: let the player claim again
                    await _repository.FindOneAndUpdateAsync(n => n.Id == id,
                        Builders<GameNotification>.Update.Set(n => n.RewardClaimed, false));
            }
            if (paid == null) return new(false, false, "Player profile not found.");
        }

        var profile = await _profileRepository!.GetByFilterAsync(p => p.PlayerId == playerId);
        return new(true, claimed == null, claimed == null ? "Reward already claimed." : "Reward claimed.",
            gems, profile?.Gems ?? 0);
    }

    public async Task<string?> DeleteAsync(string playerId, string notificationId)
    {
        var mail = (await GetPlayerGameNotificationsAsync(playerId)).FirstOrDefault(n => n.Id == notificationId);
        if (mail == null) return "Mail not found.";
        if (!mail.IsClaimed) return "Claim the reward before deleting this mail.";
        await RemoveForPlayerAsync(playerId, mail);
        return null;
    }

    public async Task<int> DeleteReadAsync(string playerId)
    {
        var old = (await GetPlayerGameNotificationsAsync(playerId))
            .Where(n => n.IsClaimed && (n.PlayerId == playerId ? n.Read : n.ReadByPlayerIds?.Contains(playerId) == true))
            .ToList();
        foreach (var mail in old)
            await RemoveForPlayerAsync(playerId, mail);
        return old.Count;
    }

    // A mail to everyone must stay for the others; a maintenance mail must stay so that a retry
    // finds it instead of sending the same gems again. Those are only hidden from this player.
    private async Task RemoveForPlayerAsync(string playerId, GameNotification mail)
    {
        string id = mail.Id;
        if (mail.PlayerId == playerId && string.IsNullOrEmpty(mail.MaintenanceCycleId))
            await _repository.DeleteAsync(id);
        else
            await _repository.FindOneAndUpdateAsync(n => n.Id == id,
                Builders<GameNotification>.Update.AddToSet(n => n.HiddenByPlayerIds, playerId));
    }

    public async Task<GameNotification> UpsertMaintenanceNotificationAsync(
        string playerId,
        string maintenanceCycleId,
        string type,
        string title,
        string message,
        DateTime? expiresAt = null,
        int rewardGems = 0)
    {
        var existing = await _repository.GetByFilterAsync(n =>
            n.PlayerId == playerId && n.MaintenanceCycleId == maintenanceCycleId);

        if (existing == null)
        {
            return await CreateGameNotificationAsync(
                playerId,
                type,
                title,
                message,
                expiresAt,
                rewardGems,
                maintenanceCycleId);
        }

        existing.Type = type;
        existing.Title = title;
        existing.Message = message;
        existing.ExpiresAt = expiresAt;
        existing.RewardGems = Math.Max(0, rewardGems);
        existing.Read = false;
        existing.HiddenByPlayerIds = [];
        await _repository.UpdateAsync(existing.Id, existing);
        return existing;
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

        if (notification.ExpiresAt <= DateTime.UtcNow)
            return new(false, false, "This mail has expired.");

        if (notification.Type == QuestCycle.MailType)
            return await ClaimQuestMailAsync(playerId, notificationId, gems);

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
