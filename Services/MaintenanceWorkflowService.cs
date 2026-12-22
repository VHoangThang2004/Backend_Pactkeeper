using GameInventoryApi.Data;
using GameInventoryApi.DTOs;
using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using Microsoft.AspNetCore.SignalR;

namespace GameInventoryApi.Services;

public class MaintenanceWorkflowService : IMaintenanceWorkflowService
{
    private static readonly HashSet<string> LiveMatchStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "pending",
        "active",
        "finishing"
    };

    private static readonly HashSet<string> ActiveCycleStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SCHEDULED",
        "DRAINING",
        "MAINTENANCE_ACTIVE"
    };

    private readonly IMongoRepository<MaintenanceCycle> _cycleRepo;
    private readonly IMongoRepository<PlayerProfile> _profileRepo;
    private readonly IMongoRepository<AdminAuditLog> _auditRepo;
    private readonly ServerState _serverState;
    private readonly ISystemConfigService _systemConfigService;
    private readonly IMatchSessionService _matchSessionService;
    private readonly IMatchQueueService _matchQueueService;
    private readonly IUserPresenceTracker _presenceTracker;
    private readonly IUserSessionService _userSessionService;
    private readonly IBalanceDraftService _draftService;
    private readonly IBalanceAnalyticsService _analyticsService;
    private readonly IGameVersionService _versionService;
    private readonly IGameNotificationService _gameNotificationService;
    private readonly IHubContext<LobbyHub> _lobbyHub;

    public MaintenanceWorkflowService(
        IMongoRepository<MaintenanceCycle> cycleRepo,
        IMongoRepository<PlayerProfile> profileRepo,
        IMongoRepository<AdminAuditLog> auditRepo,
        ServerState serverState,
        ISystemConfigService systemConfigService,
        IMatchSessionService matchSessionService,
        IMatchQueueService matchQueueService,
        IUserPresenceTracker presenceTracker,
        IUserSessionService userSessionService,
        IBalanceDraftService draftService,
        IBalanceAnalyticsService analyticsService,
        IGameVersionService versionService,
        IGameNotificationService gameNotificationService,
        IHubContext<LobbyHub> lobbyHub)
    {
        _cycleRepo = cycleRepo;
        _profileRepo = profileRepo;
        _auditRepo = auditRepo;
        _serverState = serverState;
        _systemConfigService = systemConfigService;
        _matchSessionService = matchSessionService;
        _matchQueueService = matchQueueService;
        _presenceTracker = presenceTracker;
        _userSessionService = userSessionService;
        _draftService = draftService;
        _analyticsService = analyticsService;
        _versionService = versionService;
        _gameNotificationService = gameNotificationService;
        _lobbyHub = lobbyHub;
    }

    public async Task<MaintenanceStatusResponseDto> GetCurrentStatusAsync()
    {
        var cycles = (await _cycleRepo.GetAllAsync())
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToList();

        var activeCycle = cycles.FirstOrDefault(c => ActiveCycleStatuses.Contains(c.Status));
        var activeMatches = await GetLiveMatchesAsync();
        var waitingQueue = await _matchQueueService.GetWaitingPlayersAsync() ?? [];
        var onlineStatuses = _presenceTracker.GetAllOnlineStatuses();
        int inMatchPlayers = onlineStatuses.Values.Count(s => string.Equals(s, "in_match", StringComparison.OrdinalIgnoreCase));
        int onlinePlayers = onlineStatuses.Count;
        int inLobbyPlayers = Math.Max(0, onlinePlayers - inMatchPlayers);

        var sysConfig = await _systemConfigService.GetConfigAsync();
        var activeDraft = await _draftService.GetActiveDraftAsync();
        var version = await _versionService.GetVersionConfigAsync();

        int? remainingDrainSeconds = null;
        if (activeCycle != null
            && string.Equals(activeCycle.Status, "DRAINING", StringComparison.OrdinalIgnoreCase)
            && activeCycle.DrainDeadlineUtc.HasValue)
        {
            var rem = (int)Math.Ceiling((activeCycle.DrainDeadlineUtc.Value - DateTime.UtcNow).TotalSeconds);
            remainingDrainSeconds = Math.Max(0, rem);
        }

        return new MaintenanceStatusResponseDto
        {
            ActiveCycle = activeCycle,
            RecentCycles = cycles.Take(10).ToList(),
            LoginBlocked = _serverState.LoginBlocked,
            MatchmakingBlocked = _serverState.MatchmakingBlocked,
            MaintenanceMode = sysConfig?.MaintenanceMode ?? false,
            EnableRankedQueue = sysConfig?.EnableRankedQueue ?? true,
            EnableFriendlyMatches = sysConfig?.EnableFriendlyMatches ?? true,
            EnableGachaSummons = sysConfig?.EnableGachaSummons ?? true,
            EnableTopUpStore = sysConfig?.EnableTopUpStore ?? true,
            OnlinePlayersCount = onlinePlayers,
            InLobbyPlayersCount = inLobbyPlayers,
            InMatchPlayersCount = inMatchPlayers,
            QueuedPlayersCount = waitingQueue.Count,
            ActiveMatchesCount = activeMatches.Count,
            RemainingDrainSeconds = remainingDrainSeconds,
            ActiveDraft = activeDraft,
            CurrentVersion = version.LatestVersion,
            MinSupportedVersion = version.MinSupportedVersion
        };
    }

    public async Task<MaintenanceCycle> ScheduleMaintenanceAsync(ScheduleMaintenanceDto dto, string? adminUsername)
    {
        if (dto == null) throw new ArgumentException("Maintenance schedule payload is required.");

        var allCycles = await _cycleRepo.GetAllAsync();
        var existingActive = allCycles.FirstOrDefault(c => ActiveCycleStatuses.Contains(c.Status));
        if (existingActive != null)
        {
            throw new InvalidOperationException($"Another maintenance cycle ({existingActive.Status}) is already active. Complete or cancel it first.");
        }

        string actor = NormalizeActor(adminUsername);
        var now = DateTime.UtcNow;
        int maxDrainMinutes = Math.Clamp(dto.MaxDrainMinutes <= 0 ? 60 : dto.MaxDrainMinutes, 1, 180);
        var scheduledStart = dto.ScheduledStartUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dto.ScheduledStartUtc, DateTimeKind.Utc)
            : dto.ScheduledStartUtc.ToUniversalTime();

        var version = await _versionService.GetVersionConfigAsync();
        var activeDraft = await _draftService.GetActiveDraftAsync();

        var cycle = new MaintenanceCycle
        {
            Status = "SCHEDULED",
            Title = string.IsNullOrWhiteSpace(dto.Title) ? "Scheduled Patch Maintenance" : dto.Title.Trim(),
            NoticeMessage = string.IsNullOrWhiteSpace(dto.NoticeMessage)
                ? $"Server maintenance is scheduled at {scheduledStart:yyyy-MM-dd HH:mm} UTC. New logins and matchmaking will pause while active matches finish (up to {maxDrainMinutes} minutes)."
                : dto.NoticeMessage.Trim(),
            ScheduledStartUtc = scheduledStart,
            MaxDrainMinutes = maxDrainMinutes,
            LinkedDraftId = !string.IsNullOrWhiteSpace(dto.LinkedDraftId) ? dto.LinkedDraftId.Trim() : activeDraft?.Id,
            PreviousVersion = version.LatestVersion,
            TargetVersion = !string.IsNullOrWhiteSpace(dto.TargetVersion) ? dto.TargetVersion.Trim() : (activeDraft?.TargetVersion ?? string.Empty),
            ScheduledBy = actor,
            CreatedAtUtc = now
        };

        await _cycleRepo.CreateAsync(cycle);

        if (dto.BroadcastAdvanceNotice)
        {
            await _gameNotificationService.CreateGameNotificationAsync(
                playerId: null,
                type: "Maintenance",
                title: cycle.Title,
                message: cycle.NoticeMessage,
                expiresAt: scheduledStart.AddHours(24));

            await SafeBroadcastLobbyAsync("OnMaintenanceScheduled", new
            {
                cycleId = cycle.Id,
                title = cycle.Title,
                message = cycle.NoticeMessage,
                scheduledStartUtc = cycle.ScheduledStartUtc,
                maxDrainMinutes = cycle.MaxDrainMinutes
            });
        }

        await RecordAuditAsync("ScheduleMaintenance", cycle.Id, cycle.Title, actor,
            $"Scheduled maintenance for {scheduledStart:O} (Max drain: {maxDrainMinutes}m).");

        return cycle;
    }

    public async Task<MaintenanceCycle> StartDrainAsync(string cycleId, string? adminUsername)
    {
        var cycle = await _cycleRepo.GetByIdAsync(cycleId)
            ?? throw new KeyNotFoundException("Maintenance cycle not found.");

        if (!string.Equals(cycle.Status, "SCHEDULED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot start drain from status '{cycle.Status}'.");
        }

        string actor = NormalizeActor(adminUsername);
        var now = DateTime.UtcNow;

        // 1. Stop new logins, stop matchmaking queue entry, clear waiting queue & pause all player services (Gacha, Store, Ranked, Friendly)
        _serverState.LoginBlocked = true;
        _serverState.MatchmakingBlocked = true;
        await _matchQueueService.ClearAllQueueAsync();
        await SetSystemMaintenanceModeAsync(true, cycle.Title, cycle.NoticeMessage, now.AddMinutes(cycle.MaxDrainMinutes), actor);

        cycle.Status = "DRAINING";
        cycle.DrainStartedAtUtc = now;
        cycle.DrainDeadlineUtc = now.AddMinutes(cycle.MaxDrainMinutes);
        await _cycleRepo.UpdateAsync(cycle.Id, cycle);

        await SafeBroadcastLobbyAsync("OnMaintenanceDraining", new
        {
            cycleId = cycle.Id,
            title = cycle.Title,
            message = cycle.NoticeMessage,
            drainDeadlineUtc = cycle.DrainDeadlineUtc
        });

        await RecordAuditAsync("StartMaintenanceDrain", cycle.Id, cycle.Title, actor,
            $"Blocked logins, matchmaking, Gacha & Store; cleared queue. Waiting up to {cycle.MaxDrainMinutes}m for active matches to finish.");

        // 2. If zero matches are currently active, immediately force-logout all players and enter MAINTENANCE_ACTIVE
        var liveMatches = await GetLiveMatchesAsync();
        if (liveMatches.Count == 0)
        {
            return await CompleteDrainAndKickPlayersAsync(cycle, forceStopMatches: false, actor: actor);
        }

        // 3. While active matches finish, immediately kick idle players sitting in the Lobby (not in a match)
        var idlePlayerIds = _presenceTracker.GetAllOnlineStatuses()
            .Where(kv => !string.Equals(kv.Value, "in_match", StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        await KickConnectedPlayerGroupsAsync(idlePlayerIds, cycle);

        return cycle;
    }

    public async Task<MaintenanceCycle> ForceKickAndEnterMaintenanceAsync(string cycleId, string? adminUsername)
    {
        var cycle = await _cycleRepo.GetByIdAsync(cycleId)
            ?? throw new KeyNotFoundException("Maintenance cycle not found.");

        if (!string.Equals(cycle.Status, "DRAINING", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(cycle.Status, "SCHEDULED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot force kick from status '{cycle.Status}'.");
        }

        string actor = NormalizeActor(adminUsername);
        var now = DateTime.UtcNow;

        _serverState.LoginBlocked = true;
        _serverState.MatchmakingBlocked = true;
        await _matchQueueService.ClearAllQueueAsync();
        if (!cycle.DrainStartedAtUtc.HasValue)
        {
            cycle.DrainStartedAtUtc = now;
            cycle.DrainDeadlineUtc = now.AddMinutes(cycle.MaxDrainMinutes);
        }

        await SetSystemMaintenanceModeAsync(true, cycle.Title, cycle.NoticeMessage, now.AddMinutes(30), actor);
        return await CompleteDrainAndKickPlayersAsync(cycle, forceStopMatches: true, actor: actor);
    }

    public async Task<PublishMaintenancePatchResultDto> PublishPatchDuringMaintenanceAsync(
        string cycleId,
        PublishMaintenancePatchDto dto,
        string? adminUsername)
    {
        if (dto == null) throw new ArgumentException("Publish patch payload is required.");
        if (dto.UpdateGameVersion && string.IsNullOrWhiteSpace(dto.TargetVersion))
        {
            throw new ArgumentException("TargetVersion is required when updating game version (e.g. 0.914).");
        }

        var cycle = await _cycleRepo.GetByIdAsync(cycleId)
            ?? throw new KeyNotFoundException("Maintenance cycle not found.");

        if (!string.Equals(cycle.Status, "MAINTENANCE_ACTIVE", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Action can only be completed while server is in MAINTENANCE_ACTIVE (0 active matches & players logged out).");
        }

        if (cycle.PatchPublished)
        {
            throw new InvalidOperationException("Maintenance completion has already been published for this cycle.");
        }

        string actor = NormalizeActor(adminUsername);
        var previousVersionCfg = await _versionService.GetVersionConfigAsync();
        string targetVersion = dto.UpdateGameVersion
            ? dto.TargetVersion.Trim()
            : previousVersionCfg.LatestVersion;
        string downloadUrl = (dto.DownloadUrl ?? string.Empty).Trim();
        string patchNotes = (dto.PatchNotes ?? string.Empty).Trim();

        // 1. Optionally archive previous version balance snapshot
        BalanceSnapshotDetailDto? archivedSnapshot = null;
        if (dto.UpdateGameVersion || dto.ResetBalanceBaseline)
        {
            archivedSnapshot = await _analyticsService.CreateSnapshotAsync(new CreateBalanceSnapshotDto
            {
                PatchVersion = previousVersionCfg.LatestVersion,
                Label = dto.UpdateGameVersion
                    ? $"v{previousVersionCfg.LatestVersion} Pre-Patch Archive (before v{targetVersion})"
                    : $"v{previousVersionCfg.LatestVersion} Maintenance Checkpoint",
                PatchNotes = $"Archived during maintenance cycle {cycle.Id}.",
                TriggerType = "PRE_RELEASE",
                SinceLastUpdate = true,
                ResetBalanceBaseline = !dto.UpdateGameVersion && dto.ResetBalanceBaseline
            }, actor);
        }

        // 2. Apply active staged draft if present and requested
        int appliedDraftItems = 0;
        if (dto.ApplyActiveDraft)
        {
            var activeDraft = await _draftService.GetActiveDraftAsync();
            if (activeDraft != null && activeDraft.Items.Count > 0)
            {
                appliedDraftItems = await _draftService.ApplyDraftToLiveDefinitionsAsync(activeDraft.Id, cycle.Id, actor);
                cycle.LinkedDraftId = activeDraft.Id;
            }
        }

        // 3. Either bump GameVersionConfig (Mode A: mandatory update Min = Latest)
        //    or preserve current version (Mode B: Maintenance Only, no forced client download)
        GameVersionDto updatedVersion;
        if (dto.UpdateGameVersion)
        {
            updatedVersion = await _versionService.UpdateVersionConfigAsync(new UpdateGameVersionDto
            {
                LatestVersion = targetVersion,
                MinSupportedVersion = targetVersion,
                DownloadUrl = string.IsNullOrWhiteSpace(downloadUrl)
                    ? OfficialGameVersions.CanonicalDownloadUrl
                    : downloadUrl,
                PatchNotes = patchNotes
            }, actor);
        }
        else
        {
            updatedVersion = await _versionService.GetVersionConfigAsync();
        }

        // 4. Create one idempotent claimable Gems reward mail per player
        int compensationRecipients = 0;
        int compGems = Math.Max(0, dto.CompensationGems);
        if (compGems > 0 && !cycle.CompensationSent)
        {
            var profiles = await _profileRepo.GetAllAsync();
            foreach (var profile in profiles)
            {
                if (string.IsNullOrEmpty(profile.Id)) continue;
                await _gameNotificationService.CreateGameNotificationAsync(
                    playerId: profile.PlayerId,
                    type: "Announcement",
                    title: "Maintenance Compensation",
                    message: $"Thank you for your patience during maintenance. Claim your compensation below.",
                    expiresAt: DateTime.UtcNow.AddDays(30),
                    rewardGems: compGems,
                    maintenanceCycleId: cycle.Id);
                compensationRecipients++;
            }

            cycle.CompensationGems = compGems;
            cycle.CompensationSent = true;
            cycle.CompensationRecipientCount = compensationRecipients;
        }

        // 5. Broadcast post-maintenance announcement / patch notes to all players
        string announcementTitle = string.IsNullOrWhiteSpace(dto.AnnouncementTitle)
            ? (dto.UpdateGameVersion ? $"Patch v{targetVersion} Update Notes" : "Maintenance Completed")
            : dto.AnnouncementTitle.Trim();

        string giftSummary = compensationRecipients > 0
            ? $"\n\nMaintenance Compensation: {compGems} Gems is available to claim in your Mailbox."
            : string.Empty;

        string defaultBody = dto.UpdateGameVersion
            ? $"PactKeeper has been updated to v{targetVersion}. Please download the latest build to continue playing."
            : "Scheduled server maintenance has completed. Thank you for your patience!";

        string announcementBody = (string.IsNullOrWhiteSpace(patchNotes) ? defaultBody : patchNotes) + giftSummary;

        await _gameNotificationService.CreateGameNotificationAsync(
            playerId: null,
            type: "Announcement",
            title: announcementTitle,
            message: announcementBody,
            expiresAt: DateTime.UtcNow.AddDays(30));

        var now = DateTime.UtcNow;
        cycle.PatchPublished = true;
        cycle.PreviousVersion = previousVersionCfg.LatestVersion;
        cycle.TargetVersion = targetVersion;
        cycle.DownloadUrl = updatedVersion.DownloadUrl;
        cycle.PatchNotes = patchNotes;
        cycle.ArchivedSnapshotId = archivedSnapshot?.Id;
        cycle.AppliedDraftItemCount = appliedDraftItems;
        cycle.PublishedBy = actor;
        cycle.PublishedAtUtc = now;
        await _cycleRepo.UpdateAsync(cycle.Id, cycle);

        await RecordAuditAsync(
            dto.UpdateGameVersion ? "PublishPatchInMaintenance" : "CompleteMaintenanceNoVersionBump",
            cycle.Id,
            dto.UpdateGameVersion ? $"v{targetVersion}" : $"Maintenance (v{targetVersion})",
            actor,
            dto.UpdateGameVersion
                ? $"Archived v{previousVersionCfg.LatestVersion} snapshot ({archivedSnapshot?.Id}), applied {appliedDraftItems} draft item(s), enforced mandatory v{targetVersion}, gifted {compensationRecipients} player(s)."
                : $"Completed maintenance without version bump (kept v{targetVersion}), resetBaseline={dto.ResetBalanceBaseline}, gifted {compensationRecipients} player(s).");

        return new PublishMaintenancePatchResultDto
        {
            Cycle = cycle,
            GameVersion = updatedVersion,
            ArchivedSnapshot = archivedSnapshot,
            AppliedDraftItems = appliedDraftItems,
            CompensationRecipients = compensationRecipients
        };
    }

    public async Task<MaintenanceCycle> LaunchServerAsync(string cycleId, string? adminUsername)
    {
        var cycle = await _cycleRepo.GetByIdAsync(cycleId)
            ?? throw new KeyNotFoundException("Maintenance cycle not found.");

        if (!string.Equals(cycle.Status, "MAINTENANCE_ACTIVE", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(cycle.Status, "DRAINING", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot launch server from status '{cycle.Status}'.");
        }

        string actor = NormalizeActor(adminUsername);
        var now = DateTime.UtcNow;

        _serverState.LoginBlocked = false;
        _serverState.MatchmakingBlocked = false;
        await SetSystemMaintenanceModeAsync(false, string.Empty, string.Empty, null, actor);

        cycle.Status = "COMPLETED";
        cycle.LaunchedBy = actor;
        cycle.LaunchedAtUtc = now;
        await _cycleRepo.UpdateAsync(cycle.Id, cycle);

        await SafeBroadcastLobbyAsync("OnServerLaunched", new
        {
            cycleId = cycle.Id,
            targetVersion = cycle.TargetVersion,
            launchedAtUtc = now
        });

        await RecordAuditAsync("LaunchServerAfterMaintenance", cycle.Id, cycle.Title, actor,
            $"Reopened login & matchmaking queue after maintenance (v{cycle.TargetVersion}).");

        return cycle;
    }

    public async Task<MaintenanceCycle> CancelScheduleAsync(string cycleId, string? adminUsername)
    {
        var cycle = await _cycleRepo.GetByIdAsync(cycleId)
            ?? throw new KeyNotFoundException("Maintenance cycle not found.");

        if (!string.Equals(cycle.Status, "SCHEDULED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only SCHEDULED maintenance cycles can be cancelled.");
        }

        string actor = NormalizeActor(adminUsername);
        var now = DateTime.UtcNow;
        cycle.Status = "CANCELLED";
        cycle.CancelledBy = actor;
        cycle.CancelledAtUtc = now;
        await _cycleRepo.UpdateAsync(cycle.Id, cycle);

        await RecordAuditAsync("CancelMaintenanceSchedule", cycle.Id, cycle.Title, actor,
            "Cancelled scheduled maintenance window before drain started.");

        return cycle;
    }

    public async Task ProcessScheduledTransitionsAsync(CancellationToken cancellationToken = default)
    {
        var cycles = await _cycleRepo.GetAllAsync();
        var active = cycles
            .Where(c => ActiveCycleStatuses.Contains(c.Status))
            .OrderByDescending(c => c.CreatedAtUtc)
            .FirstOrDefault();

        if (active == null) return;

        var now = DateTime.UtcNow;

        if (string.Equals(active.Status, "SCHEDULED", StringComparison.OrdinalIgnoreCase))
        {
            if (now >= active.ScheduledStartUtc)
            {
                await StartDrainAsync(active.Id, "MaintenanceScheduler");
                return;
            }

            // Automated T-24h and T-15m advance maintenance reminders (idempotent)
            var remaining = active.ScheduledStartUtc - now;
            if (remaining <= TimeSpan.FromMinutes(15) && active.Notification15mSentAtUtc == null)
            {
                await _gameNotificationService.CreateGameNotificationAsync(
                    playerId: null,
                    type: "Maintenance",
                    title: $"{active.Title} (In 15 Minutes)",
                    message: $"Server maintenance begins in less than 15 minutes at {active.ScheduledStartUtc:yyyy-MM-dd HH:mm} UTC. Please finish your current activities.",
                    expiresAt: active.ScheduledStartUtc.AddHours(6));
                await SafeBroadcastLobbyAsync("OnMaintenanceNotice", new
                {
                    cycleId = active.Id,
                    reminder = "15m",
                    title = active.Title,
                    scheduledStartUtc = active.ScheduledStartUtc
                });
                active.Notification15mSentAtUtc = now;
                await _cycleRepo.UpdateAsync(active.Id, active);
            }
            else if (remaining <= TimeSpan.FromHours(24) && remaining > TimeSpan.FromMinutes(15) && active.Notification24hSentAtUtc == null)
            {
                await _gameNotificationService.CreateGameNotificationAsync(
                    playerId: null,
                    type: "Maintenance",
                    title: $"{active.Title} (In 24 Hours)",
                    message: $"Reminder: {active.NoticeMessage}",
                    expiresAt: active.ScheduledStartUtc.AddHours(6));
                await SafeBroadcastLobbyAsync("OnMaintenanceNotice", new
                {
                    cycleId = active.Id,
                    reminder = "24h",
                    title = active.Title,
                    scheduledStartUtc = active.ScheduledStartUtc
                });
                active.Notification24hSentAtUtc = now;
                await _cycleRepo.UpdateAsync(active.Id, active);
            }
            return;
        }

        if (string.Equals(active.Status, "DRAINING", StringComparison.OrdinalIgnoreCase))
        {
            var liveMatches = await GetLiveMatchesAsync();
            bool drainExpired = active.DrainDeadlineUtc.HasValue && now >= active.DrainDeadlineUtc.Value;

            if (liveMatches.Count == 0)
            {
                await CompleteDrainAndKickPlayersAsync(active, forceStopMatches: false, actor: "MaintenanceScheduler");
            }
            else if (drainExpired)
            {
                await CompleteDrainAndKickPlayersAsync(active, forceStopMatches: true, actor: "MaintenanceScheduler");
            }
        }
        else if (string.Equals(active.Status, "MAINTENANCE_ACTIVE", StringComparison.OrdinalIgnoreCase))
        {
            // Continuously enforce 0 players in Lobby while server is in Maintenance Mode
            var strayPlayers = _presenceTracker.GetAllOnlineStatuses().Keys.ToList();
            if (strayPlayers.Count > 0)
            {
                await KickConnectedPlayerGroupsAsync(strayPlayers, active);
            }
        }
    }

    private async Task<MaintenanceCycle> CompleteDrainAndKickPlayersAsync(
        MaintenanceCycle cycle,
        bool forceStopMatches,
        string actor)
    {
        int forceStoppedCount = 0;
        if (forceStopMatches)
        {
            var liveMatches = await GetLiveMatchesAsync();
            forceStoppedCount = liveMatches.Count;
            if (forceStoppedCount > 0)
            {
                await _matchSessionService.EndAllMatchesAsync();
            }
        }

        int kickedPlayers = await _userSessionService.RevokeAllPlayerSessionsAsync();
        var now = DateTime.UtcNow;

        cycle.Status = "MAINTENANCE_ACTIVE";
        cycle.PlayersKickedAtUtc = now;
        cycle.KickedPlayerCount = kickedPlayers;
        cycle.ForceStoppedMatchCount = forceStoppedCount;
        await _cycleRepo.UpdateAsync(cycle.Id, cycle);

        // Immediately kick every connected player out of LobbyHub using both "SessionReplaced"
        // (existing Unity Client force-logout handler) and server-side Context.Abort()
        var connectedPlayerIds = _presenceTracker.GetAllOnlineStatuses().Keys.ToList();
        await KickConnectedPlayerGroupsAsync(connectedPlayerIds, cycle);
        _presenceTracker.ForceDisconnectAllPlayers();

        await SafeBroadcastLobbyAsync("OnMaintenanceForceLogout", new
        {
            cycleId = cycle.Id,
            title = cycle.Title,
            message = "Server is entering maintenance. All player sessions have been logged out.",
            kickedPlayers
        });

        await RecordAuditAsync("EnterMaintenanceAndForceLogout", cycle.Id, cycle.Title, actor,
            $"Entered MAINTENANCE_ACTIVE: force-logged-out {kickedPlayers} player account(s), notified {connectedPlayerIds.Count} live lobby connection(s), force-stopped {forceStoppedCount} match(es).");

        return cycle;
    }

    private async Task KickConnectedPlayerGroupsAsync(List<string> playerIds, MaintenanceCycle cycle)
    {
        foreach (var playerId in playerIds)
        {
            if (string.IsNullOrWhiteSpace(playerId)) continue;
            try
            {
                // Unity Client listens to "SessionReplaced" to immediately log out and return to Login screen
                await _lobbyHub.Clients.Group(playerId).SendAsync("SessionReplaced");
                await _lobbyHub.Clients.Group(playerId).SendAsync("OnMaintenanceForceLogout", new
                {
                    cycleId = cycle.Id,
                    title = cycle.Title,
                    message = "Server is entering maintenance. You have been logged out."
                });
            }
            catch
            {
                // Non-fatal: continue kicking remaining players
            }
        }

        if (playerIds.Count > 0)
        {
            // Brief flush delay so clients receive the SignalR logout event before server terminates the WebSocket
            await Task.Delay(150);
            foreach (var playerId in playerIds)
            {
                if (string.IsNullOrWhiteSpace(playerId)) continue;
                _presenceTracker.ForceDisconnectPlayer(playerId);
                try
                {
                    await _lobbyHub.Clients.Group(LobbyHub.AdminsGroup).SendAsync(
                        "OnPlayerPresenceChanged",
                        new FriendPresenceUpdateDto(playerId, IsOnline: false, Status: "offline"));
                }
                catch
                {
                    // Non-fatal
                }
            }
        }
    }

    private async Task<List<MatchSession>> GetLiveMatchesAsync()
    {
        var all = await _matchSessionService.GetAllAsync() ?? [];
        return all.Where(m => LiveMatchStatuses.Contains(m.Status ?? string.Empty)).ToList();
    }

    private async Task SetSystemMaintenanceModeAsync(
        bool maintenanceMode,
        string title,
        string message,
        DateTime? estimatedEndUtc,
        string actor)
    {
        var current = await _systemConfigService.GetConfigAsync();
        if (current == null) return;

        await _systemConfigService.UpdateConfigAsync(new UpdateSystemConfigRequestDto(
            MaintenanceMode: maintenanceMode,
            MaintenanceTitle: maintenanceMode ? title : string.Empty,
            MaintenanceMessage: maintenanceMode ? message : string.Empty,
            MaintenanceEstimatedEndUtc: estimatedEndUtc,
            MatchmakingMaxQueueSeconds: current.MatchmakingMaxQueueSeconds,
            MaxConcurrentMatches: current.MaxConcurrentMatches,
            // Pause all player-facing services during maintenance, and restore them on Service Restoration
            EnableRankedQueue: !maintenanceMode,
            EnableFriendlyMatches: !maintenanceMode,
            EnableGachaSummons: !maintenanceMode,
            EnableTopUpStore: !maintenanceMode,
            Rationale: maintenanceMode ? "Maintenance workflow activated (all player services paused)" : "Maintenance workflow completed (all services restored)"
        ), actor, "Admin");
    }

    private async Task SafeBroadcastLobbyAsync(string eventName, object payload)
    {
        try
        {
            await _lobbyHub.Clients.All.SendAsync(eventName, payload);
        }
        catch
        {
            // Non-fatal: SignalR notification failure must not block maintenance state transitions.
        }
    }

    private Task RecordAuditAsync(string action, string targetId, string targetLabel, string actor, string rationale)
    {
        return AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
        {
            Category = "Maintenance",
            Action = action,
            TargetId = targetId,
            TargetType = "MaintenanceCycle",
            TargetLabel = targetLabel,
            ActorUsername = actor,
            ActorRole = "Admin",
            Rationale = rationale,
            Timestamp = DateTime.UtcNow
        });
    }

    private static string NormalizeActor(string? adminUsername)
        => string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername.Trim();
}
