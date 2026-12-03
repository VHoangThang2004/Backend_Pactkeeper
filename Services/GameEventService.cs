using System.Globalization;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;

namespace GameInventoryApi.Services;

public class GameEventService : IGameEventService
{
    private const int VietnamUtcOffsetHours = 7;
    private const int MaxLoginDays = 7;

    private static readonly string[] DisplayOrder =
    [
        GameEventKeys.Login7Days,
        GameEventKeys.X2FirstTopUp,
        GameEventKeys.AscensionRewards,
        GameEventKeys.VisitWebsite
    ];

    private readonly IMongoRepository<GameEventConfig> _configRepo;
    private readonly IMongoRepository<PlayerEventProgress> _progressRepo;
    private readonly IPlayerProfileService _profileService;
    private readonly IMongoRepository<TopUpPack> _topUpPackRepo;
    private readonly IMongoRepository<PurchaseOrder> _purchaseOrderRepo;

    public GameEventService(
        IMongoRepository<GameEventConfig> configRepo,
        IMongoRepository<PlayerEventProgress> progressRepo,
        IPlayerProfileService profileService,
        IMongoRepository<TopUpPack> topUpPackRepo,
        IMongoRepository<PurchaseOrder> purchaseOrderRepo)
    {
        _configRepo = configRepo;
        _progressRepo = progressRepo;
        _profileService = profileService;
        _topUpPackRepo = topUpPackRepo;
        _purchaseOrderRepo = purchaseOrderRepo;
    }

    public static string GetVietnamDateKey(DateTime utcNow)
        => utcNow.AddHours(VietnamUtcOffsetHours).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task RecordDailyLoginAsync(string playerId)
    {
        if (string.IsNullOrWhiteSpace(playerId))
            return;

        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        var progress = await GetOrCreateProgressAsync(playerId);

        if (SyncAndRecordLogin(progress, configs, now))
        {
            progress.UpdatedAt = now;
            await _progressRepo.UpdateAsync(progress.Id, progress);
        }
    }

    public async Task<PlayerEventsOverviewDto> GetPlayerEventsOverviewAsync(string playerId)
    {
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        var progress = await GetOrCreateProgressAsync(playerId);

        var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        int playerLevel = Math.Max(1, profile?.Level ?? 1);
        int playerGems = Math.Max(0, profile?.Gems ?? 0);

        bool dirty = SyncAndRecordLogin(progress, configs, now);
        if (SyncAscensionCompletionFlag(progress, configs))
            dirty = true;

        var activeGemPackIds = await GetActiveGemPackIdsAsync();
        if (await SyncX2PerPackProgressAsync(progress, configs, activeGemPackIds))
            dirty = true;

        if (dirty)
        {
            progress.UpdatedAt = now;
            await _progressRepo.UpdateAsync(progress.Id, progress);
        }

        return BuildOverviewDto(configs, progress, playerLevel, playerGems, now);
    }

    public async Task<EventActionResultDto> ClaimLoginDayAsync(string playerId, int day)
    {
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        var progress = await GetOrCreateProgressAsync(playerId);
        SyncAndRecordLogin(progress, configs, now);

        var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        int playerLevel = Math.Max(1, profile?.Level ?? 1);
        int playerGems = Math.Max(0, profile?.Gems ?? 0);

        if (!configs.TryGetValue(GameEventKeys.Login7Days, out var loginCfg) || !IsTimedEventActiveNow(loginCfg, now))
        {
            return new EventActionResultDto(
                false,
                "Login 7 Days event has ended or is currently inactive.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        var rewards = GetNormalizedLoginRewards(loginCfg);
        if (day < 1 || day > rewards.Count)
        {
            return new EventActionResultDto(
                false,
                "Invalid login day.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        int unlockedDays = Math.Min(rewards.Count, progress.LoginDateKeys.Count);
        if (day > unlockedDays)
        {
            return new EventActionResultDto(
                false,
                $"Day {day} is not unlocked yet. Log in on real calendar days to unlock.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        if (progress.ClaimedLoginDays.Contains(day))
        {
            return new EventActionResultDto(
                false,
                $"Day {day} reward has already been claimed.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        int rewardGems = Math.Max(0, rewards[day - 1]);
        progress.ClaimedLoginDays.Add(day);
        progress.UpdatedAt = now;
        await _progressRepo.UpdateAsync(progress.Id, progress);

        if (rewardGems > 0)
        {
            await _profileService.AddGemsAsync(playerId, rewardGems);
            playerGems += rewardGems;
        }

        return new EventActionResultDto(
            true,
            $"Claimed Day {day} reward (+{rewardGems} Gems).",
            rewardGems,
            BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
    }

    public async Task<EventActionResultDto> ClaimAscensionRewardAsync(string playerId, int requiredLevel)
    {
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        var progress = await GetOrCreateProgressAsync(playerId);
        SyncAndRecordLogin(progress, configs, now);

        var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        int playerLevel = Math.Max(1, profile?.Level ?? 1);
        int playerGems = Math.Max(0, profile?.Gems ?? 0);

        if (!configs.TryGetValue(GameEventKeys.AscensionRewards, out var ascCfg) || !ascCfg.IsEnabled)
        {
            return new EventActionResultDto(
                false,
                "Ascension Rewards event is currently unavailable.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        var milestones = GetNormalizedAscensionMilestones(ascCfg);
        var target = milestones.FirstOrDefault(m => m.RequiredLevel == requiredLevel);
        if (target == null)
        {
            return new EventActionResultDto(
                false,
                $"Ascension milestone Lv.{requiredLevel} does not exist.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        if (progress.ClaimedAscensionLevels.Contains(requiredLevel))
        {
            return new EventActionResultDto(
                false,
                $"Ascension Lv.{requiredLevel} reward was already claimed.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        if (playerLevel < requiredLevel)
        {
            return new EventActionResultDto(
                false,
                $"Reach Level {requiredLevel} to claim this reward (current Level: {playerLevel}).",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        int rewardGems = Math.Max(0, target.RewardGems);
        progress.ClaimedAscensionLevels.Add(requiredLevel);
        SyncAscensionCompletionFlag(progress, configs);
        progress.UpdatedAt = now;
        await _progressRepo.UpdateAsync(progress.Id, progress);

        if (rewardGems > 0)
        {
            await _profileService.AddGemsAsync(playerId, rewardGems);
            playerGems += rewardGems;
        }

        return new EventActionResultDto(
            true,
            $"Claimed Ascension Lv.{requiredLevel} reward (+{rewardGems} Gems).",
            rewardGems,
            BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
    }

    public async Task<EventActionResultDto> RecordWebsiteVisitAsync(string playerId)
    {
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        var progress = await GetOrCreateProgressAsync(playerId);
        bool dirty = SyncAndRecordLogin(progress, configs, now);

        var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        int playerLevel = Math.Max(1, profile?.Level ?? 1);
        int playerGems = Math.Max(0, profile?.Gems ?? 0);

        if (!configs.TryGetValue(GameEventKeys.VisitWebsite, out var visitCfg) || !visitCfg.IsEnabled)
        {
            return new EventActionResultDto(
                false,
                "Visit Website event is currently unavailable.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        if (!progress.WebsiteVisited)
        {
            progress.WebsiteVisited = true;
            dirty = true;
        }

        if (dirty)
        {
            progress.UpdatedAt = now;
            await _progressRepo.UpdateAsync(progress.Id, progress);
        }

        return new EventActionResultDto(
            true,
            "Official website visited. You can now claim your reward.",
            0,
            BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
    }

    public async Task<EventActionResultDto> ClaimWebsiteRewardAsync(string playerId)
    {
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        var progress = await GetOrCreateProgressAsync(playerId);
        SyncAndRecordLogin(progress, configs, now);

        var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        int playerLevel = Math.Max(1, profile?.Level ?? 1);
        int playerGems = Math.Max(0, profile?.Gems ?? 0);

        if (!configs.TryGetValue(GameEventKeys.VisitWebsite, out var visitCfg) || !visitCfg.IsEnabled)
        {
            return new EventActionResultDto(
                false,
                "Visit Website event is currently unavailable.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        if (progress.WebsiteRewardClaimed)
        {
            return new EventActionResultDto(
                false,
                "Visit Website reward has already been claimed.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        if (!progress.WebsiteVisited)
        {
            return new EventActionResultDto(
                false,
                "Please click Go to visit the official website before claiming.",
                0,
                BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
        }

        int rewardGems = Math.Max(0, visitCfg.VisitRewardGems > 0 ? visitCfg.VisitRewardGems : 1000);
        progress.WebsiteRewardClaimed = true;
        progress.WebsiteCompletedAt = now;
        progress.UpdatedAt = now;
        await _progressRepo.UpdateAsync(progress.Id, progress);

        if (rewardGems > 0)
        {
            await _profileService.AddGemsAsync(playerId, rewardGems);
            playerGems += rewardGems;
        }

        return new EventActionResultDto(
            true,
            $"Claimed Visit Website reward (+{rewardGems} Gems).",
            rewardGems,
            BuildOverviewDto(configs, progress, playerLevel, playerGems, now));
    }

    /// <summary>
    /// Checks if the X2 First Top-Up event is active and whether this player has not yet consumed
    /// the bonus for the given packId. Marks the pack as used and returns bonusGems (= baseGemsAmount),
    /// or 0 if ineligible/already used.
    /// </summary>
    public async Task<int> TryConsumeX2FirstTopUpBonusAsync(string playerId, string? topUpPackId, int baseGemsAmount)
    {
        if (string.IsNullOrWhiteSpace(playerId) || string.IsNullOrWhiteSpace(topUpPackId) || baseGemsAmount <= 0)
            return 0;

        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);
        if (!configs.TryGetValue(GameEventKeys.X2FirstTopUp, out var x2Cfg) || !IsTimedEventActiveNow(x2Cfg, now))
            return 0;

        var progress = await GetOrCreateProgressAsync(playerId);
        bool dirty = SyncAndRecordLogin(progress, configs, now);

        var activeGemPackIds = await GetActiveGemPackIdsAsync();
        if (await SyncX2PerPackProgressAsync(progress, configs, activeGemPackIds))
            dirty = true;

        string normalizedPackId = topUpPackId.Trim();
        progress.X2UsedPackIds ??= [];

        if (progress.X2UsedPackIds.Contains(normalizedPackId, StringComparer.Ordinal))
        {
            if (dirty)
            {
                progress.UpdatedAt = now;
                await _progressRepo.UpdateAsync(progress.Id, progress);
            }
            return 0;
        }

        progress.X2UsedPackIds.Add(normalizedPackId);
        progress.X2FirstTopUpUsedAt = now;
        progress.X2FirstTopUpUsed = activeGemPackIds.Count > 0 &&
                                    activeGemPackIds.All(id => progress.X2UsedPackIds.Contains(id, StringComparer.Ordinal));
        progress.UpdatedAt = now;
        await _progressRepo.UpdateAsync(progress.Id, progress);

        return baseGemsAmount;
    }

    public async Task<List<AdminEventConfigDto>> GetAdminEventConfigsAsync()
    {
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);

        var result = new List<AdminEventConfigDto>();
        foreach (var key in DisplayOrder)
        {
            if (configs.TryGetValue(key, out var cfg))
                result.Add(ToAdminDto(cfg, now));
        }

        foreach (var kv in configs)
        {
            if (!DisplayOrder.Contains(kv.Key))
                result.Add(ToAdminDto(kv.Value, now));
        }

        return result;
    }

    public async Task<(bool Success, string? Error, AdminEventConfigDto? Config)> ActivateEventAsync(
        string eventKey,
        int? durationDays = null,
        bool resetCycle = true)
    {
        if (string.IsNullOrWhiteSpace(eventKey))
            return (false, "eventKey is required.", null);

        var normalizedKey = eventKey.Trim().ToLowerInvariant();
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);

        if (!configs.TryGetValue(normalizedKey, out var cfg))
            return (false, $"Event '{normalizedKey}' was not found.", null);

        cfg.IsEnabled = true;

        if (string.Equals(cfg.EventType, "timed", StringComparison.OrdinalIgnoreCase))
        {
            int defaultDays = normalizedKey == GameEventKeys.X2FirstTopUp ? 200 : 20;
            int days = durationDays.HasValue && durationDays.Value > 0
                ? durationDays.Value
                : (cfg.DefaultDurationDays > 0 ? cfg.DefaultDurationDays : defaultDays);

            cfg.StartAtUtc = now;
            cfg.EndAtUtc = now.AddDays(days);
            if (resetCycle)
                cfg.CycleNumber = Math.Max(1, cfg.CycleNumber) + 1;
        }

        cfg.UpdatedAt = now;
        await _configRepo.UpdateAsync(cfg.Id, cfg);
        return (true, null, ToAdminDto(cfg, now));
    }

    public async Task<(bool Success, string? Error, AdminEventConfigDto? Config)> DeactivateEventAsync(string eventKey)
    {
        if (string.IsNullOrWhiteSpace(eventKey))
            return (false, "eventKey is required.", null);

        var normalizedKey = eventKey.Trim().ToLowerInvariant();
        var now = DateTime.UtcNow;
        var configs = await EnsureDefaultConfigsAsync(now);

        if (!configs.TryGetValue(normalizedKey, out var cfg))
            return (false, $"Event '{normalizedKey}' was not found.", null);

        cfg.IsEnabled = false;
        if (string.Equals(cfg.EventType, "timed", StringComparison.OrdinalIgnoreCase))
            cfg.EndAtUtc = now;

        cfg.UpdatedAt = now;
        await _configRepo.UpdateAsync(cfg.Id, cfg);
        return (true, null, ToAdminDto(cfg, now));
    }

    // ── Internal helpers ──────────────────────────────────────────────────────

    private async Task<Dictionary<string, GameEventConfig>> EnsureDefaultConfigsAsync(DateTime now)
    {
        var all = await _configRepo.GetAllAsync() ?? [];
        var map = new Dictionary<string, GameEventConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in all)
        {
            if (!string.IsNullOrWhiteSpace(c.EventKey) && !map.ContainsKey(c.EventKey))
                map[c.EventKey] = c;
        }

        if (!map.ContainsKey(GameEventKeys.Login7Days))
        {
            var loginCfg = new GameEventConfig
            {
                EventKey = GameEventKeys.Login7Days,
                Title = "Login 7 Days",
                EventType = "timed",
                IsEnabled = true,
                DefaultDurationDays = 20,
                StartAtUtc = now,
                EndAtUtc = now.AddDays(20),
                CycleNumber = 1,
                LoginDayRewards = [160, 160, 320, 160, 160, 160, 480],
                UpdatedAt = now
            };
            await _configRepo.CreateAsync(loginCfg);
            map[loginCfg.EventKey] = loginCfg;
        }

        if (!map.ContainsKey(GameEventKeys.X2FirstTopUp))
        {
            var x2Cfg = new GameEventConfig
            {
                EventKey = GameEventKeys.X2FirstTopUp,
                Title = "X2 First Top Up",
                EventType = "timed",
                IsEnabled = true,
                DefaultDurationDays = 200,
                StartAtUtc = now,
                EndAtUtc = now.AddDays(200),
                CycleNumber = 1,
                UpdatedAt = now
            };
            await _configRepo.CreateAsync(x2Cfg);
            map[x2Cfg.EventKey] = x2Cfg;
        }

        if (!map.ContainsKey(GameEventKeys.AscensionRewards))
        {
            var ascCfg = new GameEventConfig
            {
                EventKey = GameEventKeys.AscensionRewards,
                Title = "Ascension Rewards",
                EventType = "one_time",
                IsEnabled = true,
                CycleNumber = 1,
                AscensionMilestones =
                [
                    new AscensionMilestoneConfig { RequiredLevel = 2, RewardGems = 500 },
                    new AscensionMilestoneConfig { RequiredLevel = 5, RewardGems = 800 },
                    new AscensionMilestoneConfig { RequiredLevel = 10, RewardGems = 1000 },
                    new AscensionMilestoneConfig { RequiredLevel = 15, RewardGems = 1200 },
                    new AscensionMilestoneConfig { RequiredLevel = 20, RewardGems = 1400 },
                    new AscensionMilestoneConfig { RequiredLevel = 30, RewardGems = 1600 }
                ],
                UpdatedAt = now
            };
            await _configRepo.CreateAsync(ascCfg);
            map[ascCfg.EventKey] = ascCfg;
        }

        if (!map.ContainsKey(GameEventKeys.VisitWebsite))
        {
            var visitCfg = new GameEventConfig
            {
                EventKey = GameEventKeys.VisitWebsite,
                Title = "Visit Official Website",
                EventType = "one_time",
                IsEnabled = true,
                CycleNumber = 1,
                VisitRewardGems = 1000,
                UpdatedAt = now
            };
            await _configRepo.CreateAsync(visitCfg);
            map[visitCfg.EventKey] = visitCfg;
        }

        return map;
    }

    private async Task<PlayerEventProgress> GetOrCreateProgressAsync(string playerId)
    {
        var existing = await _progressRepo.GetByFilterAsync(p => p.PlayerId == playerId);
        if (existing != null)
        {
            existing.LoginDateKeys ??= [];
            existing.ClaimedLoginDays ??= [];
            existing.ClaimedAscensionLevels ??= [];
            existing.X2UsedPackIds ??= [];
            return existing;
        }

        var created = new PlayerEventProgress
        {
            PlayerId = playerId,
            LoginCycleNumber = 1,
            X2TopUpCycleNumber = 1,
            UpdatedAt = DateTime.UtcNow
        };
        await _progressRepo.CreateAsync(created);
        return created;
    }

    private static bool SyncAndRecordLogin(
        PlayerEventProgress progress,
        Dictionary<string, GameEventConfig> configs,
        DateTime now)
    {
        bool dirty = false;

        if (configs.TryGetValue(GameEventKeys.Login7Days, out var loginCfg))
        {
            int targetCycle = Math.Max(1, loginCfg.CycleNumber);
            if (progress.LoginCycleNumber != targetCycle)
            {
                progress.LoginCycleNumber = targetCycle;
                progress.LoginDateKeys.Clear();
                progress.ClaimedLoginDays.Clear();
                dirty = true;
            }

            if (IsTimedEventActiveNow(loginCfg, now))
            {
                string todayKey = GetVietnamDateKey(now);
                if (progress.LoginDateKeys.Count < MaxLoginDays &&
                    !progress.LoginDateKeys.Contains(todayKey, StringComparer.Ordinal))
                {
                    progress.LoginDateKeys.Add(todayKey);
                    dirty = true;
                }
            }
        }

        if (configs.TryGetValue(GameEventKeys.X2FirstTopUp, out var x2Cfg))
        {
            int targetCycle = Math.Max(1, x2Cfg.CycleNumber);
            if (progress.X2TopUpCycleNumber != targetCycle)
            {
                progress.X2TopUpCycleNumber = targetCycle;
                progress.X2FirstTopUpUsed = false;
                progress.X2FirstTopUpUsedAt = null;
                progress.X2UsedPackIds.Clear();
                dirty = true;
            }
        }

        return dirty;
    }

    private async Task<List<string>> GetActiveGemPackIdsAsync()
    {
        var packs = await _topUpPackRepo.GetAllAsync() ?? [];
        return packs
            .Where(p => p.IsAvailable && p.GemsAmount > 0 && !string.IsNullOrWhiteSpace(p.Id))
            .Select(p => p.Id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private async Task<bool> SyncX2PerPackProgressAsync(
        PlayerEventProgress progress,
        Dictionary<string, GameEventConfig> configs,
        List<string> activeGemPackIds)
    {
        bool dirty = false;
        progress.X2UsedPackIds ??= [];

        if (!configs.TryGetValue(GameEventKeys.X2FirstTopUp, out var x2Cfg))
            return false;

        // Legacy self-healing migration: accounts that already consumed account-wide X2 before per-pack support
        if (progress.X2FirstTopUpUsed && progress.X2UsedPackIds.Count == 0)
        {
            var orders = await _purchaseOrderRepo.GetAllByFilterAsync(
                o => o.PlayerId == progress.PlayerId &&
                     o.Status == PurchaseOrderStatus.Confirmed &&
                     o.GemsAmount > 0) ?? [];

            foreach (var order in orders)
            {
                if (string.IsNullOrWhiteSpace(order.TopUpPackId))
                    continue;

                var effectiveTime = order.ConfirmedAt ?? order.CreatedAt;
                if (x2Cfg.StartAtUtc.HasValue && effectiveTime < x2Cfg.StartAtUtc.Value)
                    continue;
                if (x2Cfg.EndAtUtc.HasValue && effectiveTime > x2Cfg.EndAtUtc.Value)
                    continue;

                string packId = order.TopUpPackId.Trim();
                if (!progress.X2UsedPackIds.Contains(packId, StringComparer.Ordinal))
                {
                    progress.X2UsedPackIds.Add(packId);
                    dirty = true;
                }
            }
        }

        bool allPacksUsed = activeGemPackIds.Count > 0 &&
                            activeGemPackIds.All(id => progress.X2UsedPackIds.Contains(id, StringComparer.Ordinal));

        if (progress.X2FirstTopUpUsed != allPacksUsed)
        {
            progress.X2FirstTopUpUsed = allPacksUsed;
            dirty = true;
        }

        return dirty;
    }

    private static bool SyncAscensionCompletionFlag(
        PlayerEventProgress progress,
        Dictionary<string, GameEventConfig> configs)
    {
        if (!configs.TryGetValue(GameEventKeys.AscensionRewards, out var ascCfg))
            return false;

        var milestones = GetNormalizedAscensionMilestones(ascCfg);
        bool allClaimed = milestones.Count > 0 &&
                          milestones.All(m => progress.ClaimedAscensionLevels.Contains(m.RequiredLevel));

        if (progress.AscensionCompleted != allClaimed)
        {
            progress.AscensionCompleted = allClaimed;
            return true;
        }
        return false;
    }

    private static bool IsTimedEventActiveNow(GameEventConfig cfg, DateTime now)
    {
        if (!cfg.IsEnabled)
            return false;
        if (cfg.StartAtUtc.HasValue && now < cfg.StartAtUtc.Value)
            return false;
        if (cfg.EndAtUtc.HasValue && now >= cfg.EndAtUtc.Value)
            return false;
        return true;
    }

    private static long GetRemainingSeconds(GameEventConfig cfg, DateTime now)
    {
        if (!string.Equals(cfg.EventType, "timed", StringComparison.OrdinalIgnoreCase) || !cfg.EndAtUtc.HasValue)
            return 0;

        double diff = (cfg.EndAtUtc.Value - now).TotalSeconds;
        return diff > 0 ? (long)Math.Ceiling(diff) : 0;
    }

    private static List<int> GetNormalizedLoginRewards(GameEventConfig cfg)
    {
        if (cfg.LoginDayRewards != null && cfg.LoginDayRewards.Count == MaxLoginDays)
            return cfg.LoginDayRewards;
        return [160, 160, 320, 160, 160, 160, 480];
    }

    private static List<AscensionMilestoneConfig> GetNormalizedAscensionMilestones(GameEventConfig cfg)
    {
        if (cfg.AscensionMilestones != null && cfg.AscensionMilestones.Count > 0)
            return cfg.AscensionMilestones.OrderBy(m => m.RequiredLevel).ToList();

        return
        [
            new AscensionMilestoneConfig { RequiredLevel = 2, RewardGems = 500 },
            new AscensionMilestoneConfig { RequiredLevel = 5, RewardGems = 800 },
            new AscensionMilestoneConfig { RequiredLevel = 10, RewardGems = 1000 },
            new AscensionMilestoneConfig { RequiredLevel = 15, RewardGems = 1200 },
            new AscensionMilestoneConfig { RequiredLevel = 20, RewardGems = 1400 },
            new AscensionMilestoneConfig { RequiredLevel = 30, RewardGems = 1600 }
        ];
    }

    private static PlayerEventsOverviewDto BuildOverviewDto(
        Dictionary<string, GameEventConfig> configs,
        PlayerEventProgress progress,
        int playerLevel,
        int playerGems,
        DateTime now)
    {
        var items = new List<EventItemStateDto>();

        foreach (var key in DisplayOrder)
        {
            if (!configs.TryGetValue(key, out var cfg))
                continue;

            bool isTimed = string.Equals(cfg.EventType, "timed", StringComparison.OrdinalIgnoreCase);
            bool isTimeExpired = isTimed && cfg.EndAtUtc.HasValue && now >= cfg.EndAtUtc.Value;
            long remainingSeconds = isTimed && cfg.IsEnabled && !isTimeExpired
                ? GetRemainingSeconds(cfg, now)
                : 0;

            int unlockedLoginDays = 0;
            var loginSlots = new List<LoginDaySlotDto>();
            bool x2Used = false;
            var x2UsedPackIds = new List<string>();
            var ascensionSlots = new List<AscensionRewardSlotDto>();
            int visitRewardGems = 0;
            bool websiteVisited = false;
            bool websiteRewardClaimed = false;
            bool isCompleted = false;
            bool isVisible = false;

            switch (key)
            {
                case GameEventKeys.Login7Days:
                {
                    var rewards = GetNormalizedLoginRewards(cfg);
                    unlockedLoginDays = Math.Min(rewards.Count, progress.LoginDateKeys.Count);
                    for (int i = 0; i < rewards.Count; i++)
                    {
                        int day = i + 1;
                        loginSlots.Add(new LoginDaySlotDto(
                            Day: day,
                            RewardGems: rewards[i],
                            IsUnlocked: day <= unlockedLoginDays,
                            IsClaimed: progress.ClaimedLoginDays.Contains(day)
                        ));
                    }
                    isCompleted = loginSlots.All(s => s.IsClaimed);
                    isVisible = IsTimedEventActiveNow(cfg, now);
                    break;
                }

                case GameEventKeys.X2FirstTopUp:
                {
                    x2UsedPackIds = (progress.X2UsedPackIds ?? []).ToList();
                    x2Used = progress.X2FirstTopUpUsed;
                    isCompleted = x2Used;
                    isVisible = IsTimedEventActiveNow(cfg, now);
                    break;
                }

                case GameEventKeys.AscensionRewards:
                {
                    var milestones = GetNormalizedAscensionMilestones(cfg);
                    foreach (var m in milestones)
                    {
                        ascensionSlots.Add(new AscensionRewardSlotDto(
                            RequiredLevel: m.RequiredLevel,
                            RewardGems: m.RewardGems,
                            IsUnlocked: playerLevel >= m.RequiredLevel,
                            IsClaimed: progress.ClaimedAscensionLevels.Contains(m.RequiredLevel)
                        ));
                    }
                    isCompleted = ascensionSlots.Count > 0 && ascensionSlots.All(s => s.IsClaimed);
                    isVisible = cfg.IsEnabled && !isCompleted;
                    break;
                }

                case GameEventKeys.VisitWebsite:
                {
                    visitRewardGems = cfg.VisitRewardGems > 0 ? cfg.VisitRewardGems : 1000;
                    websiteVisited = progress.WebsiteVisited;
                    websiteRewardClaimed = progress.WebsiteRewardClaimed;
                    isCompleted = websiteRewardClaimed;
                    isVisible = cfg.IsEnabled && !isCompleted;
                    break;
                }
            }

            items.Add(new EventItemStateDto(
                EventKey: cfg.EventKey,
                Title: cfg.Title,
                EventType: cfg.EventType,
                IsEnabled: cfg.IsEnabled,
                IsTimeExpired: isTimeExpired,
                IsCompleted: isCompleted,
                IsVisible: isVisible,
                RemainingSeconds: remainingSeconds,
                StartAtUtc: cfg.StartAtUtc,
                EndAtUtc: cfg.EndAtUtc,
                CycleNumber: cfg.CycleNumber,
                UnlockedLoginDays: unlockedLoginDays,
                LoginDays: loginSlots,
                X2FirstTopUpUsed: x2Used,
                X2UsedPackIds: x2UsedPackIds,
                AscensionItems: ascensionSlots,
                VisitRewardGems: visitRewardGems,
                WebsiteVisited: websiteVisited,
                WebsiteRewardClaimed: websiteRewardClaimed
            ));
        }

        return new PlayerEventsOverviewDto(
            ServerTimeUtc: now,
            TodayDateKey: GetVietnamDateKey(now),
            PlayerLevel: playerLevel,
            PlayerGems: playerGems,
            Events: items
        );
    }

    private static AdminEventConfigDto ToAdminDto(GameEventConfig cfg, DateTime now)
    {
        bool isTimed = string.Equals(cfg.EventType, "timed", StringComparison.OrdinalIgnoreCase);
        bool isActiveNow = isTimed ? IsTimedEventActiveNow(cfg, now) : cfg.IsEnabled;
        return new AdminEventConfigDto(
            EventKey: cfg.EventKey,
            Title: cfg.Title,
            EventType: cfg.EventType,
            IsEnabled: cfg.IsEnabled,
            IsActiveNow: isActiveNow,
            DefaultDurationDays: cfg.DefaultDurationDays,
            RemainingSeconds: isActiveNow ? GetRemainingSeconds(cfg, now) : 0,
            StartAtUtc: cfg.StartAtUtc,
            EndAtUtc: cfg.EndAtUtc,
            CycleNumber: cfg.CycleNumber,
            UpdatedAt: cfg.UpdatedAt
        );
    }
}
