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

        // Merge legacy separate compensation mail + admin announcement into the same
        // player-specific, claimable notification when both were created by the old flow.
        var hiddenAnnouncementIds = new HashSet<string>();
        var legacyRewardMails = ordered.Where(n => n.PlayerId == playerId
            && n.RewardGems > 0
            && !string.IsNullOrWhiteSpace(n.MaintenanceCycleId)).ToList();
        foreach (var rewardMail in legacyRewardMails)
        {
            string compensationLine = $"Maintenance Compensation: {rewardMail.RewardGems} Gems is available to claim in your Mailbox.";
            var announcement = ordered.FirstOrDefault(n =>
            {
                bool isBroadcastAnnouncement = (string.IsNullOrEmpty(n.PlayerId) || n.PlayerId == "*")
                    && string.Equals(n.Type, "Announcement", StringComparison.OrdinalIgnoreCase);
                double minutesApart = Math.Abs((n.CreatedAt - rewardMail.CreatedAt).TotalMinutes);
                bool sameAdminTitle = string.Equals(n.Title?.Trim(), rewardMail.Title?.Trim(), StringComparison.OrdinalIgnoreCase);
                bool hasLegacyRewardLine = (n.Message ?? string.Empty).Contains(compensationLine, StringComparison.Ordinal);
                return isBroadcastAnnouncement && minutesApart <= 30 && (sameAdminTitle || hasLegacyRewardLine);
            });

            if (announcement == null) continue;

            rewardMail.Type = announcement.Type;
            rewardMail.Title = announcement.Title;
            rewardMail.Message = announcement.Message;
            if (!(rewardMail.Message ?? string.Empty).Contains("Maintenance Compensation", StringComparison.OrdinalIgnoreCase))
                rewardMail.Message += $"\n\nMaintenance Compensation: {rewardMail.RewardGems} Gems is available to claim below.";
            rewardMail.Read = false;
            await _repository.UpdateAsync(rewardMail.Id, rewardMail);
            hiddenAnnouncementIds.Add(announcement.Id);
        }
        if (hiddenAnnouncementIds.Count > 0)
            ordered.RemoveAll(n => hiddenAnnouncementIds.Contains(n.Id));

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

        var profile = _profileRepository == null
            ? null
            : await _profileRepository.GetByFilterAsync(p => p.PlayerId == playerId);
        var claimed = profile?.ClaimedMaintenanceNotificationIds ?? [];
        foreach (var notification in ordered)
            notification.IsClaimed = notification.RewardGems <= 0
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
            notif.Read = true;
            await _repository.UpdateAsync(notificationId, notif);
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
            notif.Read = true;
            await _repository.UpdateAsync(notif.Id, notif);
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
