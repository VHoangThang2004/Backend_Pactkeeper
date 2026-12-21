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

        // 1. Stop new logins & stop matchmaking queue entry
        _serverState.LoginBlocked = true;
        _serverState.MatchmakingBlocked = true;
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
            $"Blocked logins & matchmaking queue. Waiting up to {cycle.MaxDrainMinutes}m for active matches to finish.");

        // 2. If zero matches are currently active, immediately force-logout players and enter MAINTENANCE_ACTIVE
        var liveMatches = await GetLiveMatchesAsync();
        if (liveMatches.Count == 0)
        {
            return await CompleteDrainAndKickPlayersAsync(cycle, forceStopMatches: false, actor: actor);
        }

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
        if (string.IsNullOrWhiteSpace(dto.TargetVersion))
        {
            throw new ArgumentException("TargetVersion is required (e.g. 0.913).");
        }

        var cycle = await _cycleRepo.GetByIdAsync(cycleId)
            ?? throw new KeyNotFoundException("Maintenance cycle not found.");

        if (!string.Equals(cycle.Status, "MAINTENANCE_ACTIVE", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Patch can only be published while server is in MAINTENANCE_ACTIVE (0 active matches & players logged out).");
        }

        if (cycle.PatchPublished)
        {
            throw new InvalidOperationException("A patch has already been published for this maintenance cycle.");
        }

        string actor = NormalizeActor(adminUsername);
        string targetVersion = dto.TargetVersion.Trim();
        string downloadUrl = (dto.DownloadUrl ?? string.Empty).Trim();
        string patchNotes = (dto.PatchNotes ?? string.Empty).Trim();

        var previousVersionCfg = await _versionService.GetVersionConfigAsync();

        // 1. Freeze & archive BalanceVersionSnapshot of the closing version BEFORE applying new stats
        var archivedSnapshot = await _analyticsService.CreateSnapshotAsync(new CreateBalanceSnapshotDto
        {
            PatchVersion = previousVersionCfg.LatestVersion,
            Label = $"v{previousVersionCfg.LatestVersion} Pre-Patch Archive (before v{targetVersion})",
            PatchNotes = $"Automatically archived during maintenance cycle {cycle.Id} prior to publishing v{targetVersion}.",
            TriggerType = "PRE_RELEASE",
            SinceLastUpdate = true,
            ResetBalanceBaseline = false
        }, actor);

        // 2. Atomically apply staged BalancePatchDraft to live Unit/Weapon/Trinket definitions (if requested)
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

        // 3. Bump GameVersionConfig with MANDATORY update policy (MinSupportedVersion == LatestVersion)
        // and reset BalanceWindowStartUtc = UtcNow so post-update matches are measured cleanly.
        var updatedVersion = await _versionService.UpdateVersionConfigAsync(new UpdateGameVersionDto
        {
            LatestVersion = targetVersion,
            MinSupportedVersion = targetVersion,
            DownloadUrl = string.IsNullOrWhiteSpace(downloadUrl) ? previousVersionCfg.DownloadUrl : downloadUrl,
            PatchNotes = patchNotes
        }, actor);

        // 4. Optional idempotent server-wide maintenance compensation (Gems / Gold)
        int compensationRecipients = 0;
        int compGems = Math.Max(0, dto.CompensationGems);
        int compGold = Math.Max(0, dto.CompensationGold);
        if ((compGems > 0 || compGold > 0) && !cycle.CompensationSent)
        {
            var profiles = await _profileRepo.GetAllAsync();
            foreach (var profile in profiles)
            {
                if (string.IsNullOrEmpty(profile.Id)) continue;
                profile.Gems += compGems;
                profile.Gold += compGold;
                await _profileRepo.UpdateAsync(profile.Id, profile);
                compensationRecipients++;
            }

            cycle.CompensationGems = compGems;
            cycle.CompensationGold = compGold;
            cycle.CompensationSent = true;
            cycle.CompensationRecipientCount = compensationRecipients;
        }

        // 5. Publish detailed Patch Notes & Compensation announcement to all players
        string announcementTitle = string.IsNullOrWhiteSpace(dto.AnnouncementTitle)
            ? $"Patch v{targetVersion} Update Notes"
            : dto.AnnouncementTitle.Trim();

        string giftSummary = compensationRecipients > 0
            ? $"\n\nMaintenance Compensation: {(compGems > 0 ? $"{compGems} Gems" : "")}{(compGems > 0 && compGold > 0 ? " + " : "")}{(compGold > 0 ? $"{compGold} Gold" : "")} delivered to all players."
            : string.Empty;

        string announcementBody = (string.IsNullOrWhiteSpace(patchNotes)
            ? $"PactKeeper has been updated to v{targetVersion}. Please download the latest build to continue playing."
            : patchNotes) + giftSummary;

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
        cycle.ArchivedSnapshotId = archivedSnapshot.Id;
        cycle.AppliedDraftItemCount = appliedDraftItems;
        cycle.PublishedBy = actor;
        cycle.PublishedAtUtc = now;
        await _cycleRepo.UpdateAsync(cycle.Id, cycle);

        await RecordAuditAsync("PublishPatchInMaintenance", cycle.Id, $"v{targetVersion}", actor,
            $"Archived v{previousVersionCfg.LatestVersion} snapshot ({archivedSnapshot.Id}), applied {appliedDraftItems} draft item(s), enforced mandatory v{targetVersion} (Min=Latest), gifted {compensationRecipients} player(s).");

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

        if (string.Equals(active.Status, "SCHEDULED", StringComparison.OrdinalIgnoreCase)
            && now >= active.ScheduledStartUtc)
        {
            await StartDrainAsync(active.Id, "MaintenanceScheduler");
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

        await SafeBroadcastLobbyAsync("OnMaintenanceForceLogout", new
        {
            cycleId = cycle.Id,
            title = cycle.Title,
            message = "Server is entering maintenance. All player sessions have been logged out.",
            kickedPlayers
        });

        await RecordAuditAsync("EnterMaintenanceAndForceLogout", cycle.Id, cycle.Title, actor,
            $"Entered MAINTENANCE_ACTIVE: force-logged-out {kickedPlayers} player account(s), force-stopped {forceStoppedCount} match(es).");

        return cycle;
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
            EnableRankedQueue: current.EnableRankedQueue,
            EnableFriendlyMatches: current.EnableFriendlyMatches,
            EnableGachaSummons: current.EnableGachaSummons,
            EnableTopUpStore: current.EnableTopUpStore,
            Rationale: maintenanceMode ? "Maintenance workflow activated" : "Maintenance workflow completed (Server Launched)"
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
