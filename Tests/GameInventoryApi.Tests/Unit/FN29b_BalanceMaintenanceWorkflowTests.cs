using GameInventoryApi.DTOs;
using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Moq;

namespace GameInventoryApi.Tests.Unit;

public class FN29b_BalanceMaintenanceWorkflowTests
{
    private sealed class Harness
    {
        public InMemoryMongoRepository<UnitDefinition> Units { get; } = new();
        public InMemoryMongoRepository<WeaponDefinition> Weapons { get; } = new();
        public InMemoryMongoRepository<TrinketDefinition> Trinkets { get; } = new();
        public InMemoryMongoRepository<BalancePatchDraft> Drafts { get; } = new();
        public InMemoryMongoRepository<MaintenanceCycle> Cycles { get; } = new();
        public InMemoryMongoRepository<GameVersionConfig> Versions { get; } = new();
        public InMemoryMongoRepository<BalanceVersionSnapshot> Snapshots { get; } = new();
        public InMemoryMongoRepository<MatchUnitTelemetry> Telemetry { get; } = new();
        public InMemoryMongoRepository<MatchHistory> MatchHistories { get; } = new();
        public InMemoryMongoRepository<User> Users { get; } = new();
        public InMemoryMongoRepository<PlayerProfile> Profiles { get; } = new();
        public InMemoryMongoRepository<GameNotification> GameNotifications { get; } = new();
        public InMemoryMongoRepository<AdminAuditLog> AuditLogs { get; } = new();

        public ServerState ServerState { get; } = new();
        public SystemConfig CurrentSystemConfig { get; set; } = new();
        public List<MatchSession> ActiveMatches { get; set; } = [];
        public List<MatchQueueEntry> WaitingQueue { get; set; } = [];
        public UserPresenceTracker PresenceTracker { get; } = new();

        public GameVersionService VersionService { get; }
        public BalanceAnalyticsService AnalyticsService { get; }
        public BalanceDraftService DraftService { get; }
        public UserSessionService UserSessionService { get; }
        public GameNotificationService NotificationService { get; }
        public MaintenanceWorkflowService MaintenanceService { get; }
        public Mock<IMatchSessionService> MatchSessionMock { get; } = new();
        public Mock<IMatchQueueService> MatchQueueMock { get; } = new();

        public Harness()
        {
            Units.CreateAsync(new UnitDefinition
            {
                UId = 101,
                UnitName = "Slayer",
                StatsByGrade =
                [
                    new UnitGradeStats { Grade = 1, MaxHP = 300, Speed = 10, MaxSkillPoint = 4, DamageMultiplier = 100, DamageReduction = 0 }
                ]
            }).GetAwaiter().GetResult();

            Users.CreateAsync(new User { Username = "player_a", Role = "Player", TokenVersion = 1 }).GetAwaiter().GetResult();
            Users.CreateAsync(new User { Username = "player_b", Role = "Player", TokenVersion = 3 }).GetAwaiter().GetResult();
            Users.CreateAsync(new User { Username = "admin_1", Role = "Admin", TokenVersion = 2 }).GetAwaiter().GetResult();
            Users.CreateAsync(new User { Username = "mod_1", Role = "Moderator", TokenVersion = 5 }).GetAwaiter().GetResult();

            Profiles.CreateAsync(new PlayerProfile { PlayerId = "p1", Username = "player_a", Gems = 100, Gold = 500 }).GetAwaiter().GetResult();
            Profiles.CreateAsync(new PlayerProfile { PlayerId = "p2", Username = "player_b", Gems = 250, Gold = 1000 }).GetAwaiter().GetResult();

            var unitService = new UnitDefinitionService(Units);
            var weaponService = new WeaponDefinitionService(Weapons);
            var trinketService = new TrinketDefinitionService(Trinkets);
            var skillService = new SkillDefinitionService(new InMemoryMongoRepository<SkillDefinition>());
            var matchHistoryMock = new Mock<IMatchHistoryService>();
            matchHistoryMock.Setup(m => m.GetAllAsync()).ReturnsAsync(new List<MatchHistory>());

            VersionService = new GameVersionService(Versions, AuditLogs);
            AnalyticsService = new BalanceAnalyticsService(
                Telemetry,
                matchHistoryMock.Object,
                VersionService,
                unitService,
                weaponService,
                trinketService,
                skillService,
                Snapshots,
                AuditLogs);
            DraftService = new BalanceDraftService(Drafts, Units, Weapons, Trinkets, VersionService, AuditLogs);
            UserSessionService = new UserSessionService(Users);

            var sysConfigMock = new Mock<ISystemConfigService>();
            sysConfigMock.Setup(s => s.GetConfigAsync()).ReturnsAsync(() => CurrentSystemConfig);
            sysConfigMock.Setup(s => s.UpdateConfigAsync(It.IsAny<UpdateSystemConfigRequestDto>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((UpdateSystemConfigRequestDto dto, string _, string _) =>
                {
                    CurrentSystemConfig.MaintenanceMode = dto.MaintenanceMode;
                    CurrentSystemConfig.MaintenanceTitle = dto.MaintenanceTitle ?? string.Empty;
                    CurrentSystemConfig.MaintenanceMessage = dto.MaintenanceMessage ?? string.Empty;
                    CurrentSystemConfig.MaintenanceEstimatedEndUtc = dto.MaintenanceEstimatedEndUtc;
                    CurrentSystemConfig.EnableRankedQueue = dto.EnableRankedQueue;
                    CurrentSystemConfig.EnableFriendlyMatches = dto.EnableFriendlyMatches;
                    CurrentSystemConfig.EnableGachaSummons = dto.EnableGachaSummons;
                    CurrentSystemConfig.EnableTopUpStore = dto.EnableTopUpStore;
                    return CurrentSystemConfig;
                });

            MatchSessionMock.Setup(m => m.GetAllAsync()).ReturnsAsync(() => ActiveMatches);
            MatchSessionMock.Setup(m => m.EndAllMatchesAsync()).Callback(() => ActiveMatches.Clear()).Returns(Task.CompletedTask);
            MatchQueueMock.Setup(q => q.GetWaitingPlayersAsync()).ReturnsAsync(() => WaitingQueue);
            MatchQueueMock.Setup(q => q.ClearAllQueueAsync()).Callback(() => WaitingQueue.Clear()).Returns(Task.CompletedTask);

            NotificationService = new GameNotificationService(GameNotifications, Profiles);

            var hubMock = new Mock<IHubContext<LobbyHub>>();
            var clientsMock = new Mock<IHubClients>();
            var proxyMock = new Mock<IClientProxy>();
            proxyMock.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            clientsMock.Setup(c => c.All).Returns(proxyMock.Object);
            clientsMock.Setup(c => c.Group(It.IsAny<string>())).Returns(proxyMock.Object);
            hubMock.Setup(h => h.Clients).Returns(clientsMock.Object);

            MaintenanceService = new MaintenanceWorkflowService(
                Cycles,
                Profiles,
                AuditLogs,
                ServerState,
                sysConfigMock.Object,
                MatchSessionMock.Object,
                MatchQueueMock.Object,
                PresenceTracker,
                UserSessionService,
                DraftService,
                AnalyticsService,
                VersionService,
                NotificationService,
                hubMock.Object);
        }
    }

    [Fact]
    public async Task StageDraft_SpeedAndSpChange_ClassifiesAsTempo_AndDoesNotMutateLiveUnit()
    {
        var h = new Harness();

        var draft = await h.DraftService.UpsertDraftItemAsync(new UpsertBalanceDraftItemDto
        {
            EntityType = "UNIT",
            EntityId = 101,
            Grade = 1,
            ProposedStats = new BalanceStatSnapshot
            {
                MaxHP = 300,
                Speed = 8,
                MaxSkillPoint = 3,
                DamageMultiplier = 100,
                DamageReduction = 0
            },
            TargetVersion = "0.913",
            Rationale = "Reduce Slayer tempo slightly after 68% winrate."
        }, "admin_1");

        Assert.Equal("DRAFT", draft.Status);
        Assert.Single(draft.Items);
        Assert.Equal("TEMPO_SPEED_SP", draft.Items[0].StrategyTier);
        Assert.False(draft.Items[0].ModifiesHp);

        // Live unit must remain completely untouched until maintenance publish
        var liveUnit = (await h.Units.GetAllAsync()).Single(u => u.UId == 101);
        Assert.Equal(10, liveUnit.StatsByGrade[0].Speed);
        Assert.Equal(4, liveUnit.StatsByGrade[0].MaxSkillPoint);
    }

    [Fact]
    public async Task StageDraft_MaxHpChange_RequiresRationale_AndFlagsHighRiskWarning()
    {
        var h = new Harness();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.DraftService.UpsertDraftItemAsync(new UpsertBalanceDraftItemDto
            {
                EntityType = "UNIT",
                EntityId = 101,
                Grade = 1,
                ProposedStats = new BalanceStatSnapshot
                {
                    MaxHP = 260,
                    Speed = 10,
                    MaxSkillPoint = 4,
                    DamageMultiplier = 100,
                    DamageReduction = 0
                },
                Rationale = ""
            }, "admin_1"));

        Assert.Contains("MaxHP", ex.Message, StringComparison.OrdinalIgnoreCase);

        var draft = await h.DraftService.UpsertDraftItemAsync(new UpsertBalanceDraftItemDto
        {
            EntityType = "UNIT",
            EntityId = 101,
            Grade = 1,
            ProposedStats = new BalanceStatSnapshot
            {
                MaxHP = 260,
                Speed = 10,
                MaxSkillPoint = 4,
                DamageMultiplier = 100,
                DamageReduction = 0
            },
            Rationale = "Extreme outlier even after tempo nerfs; compensating with +2 Speed."
        }, "admin_1");

        Assert.Equal("HIGH_RISK_HP", draft.Items[0].StrategyTier);
        Assert.True(draft.Items[0].ModifiesHp);
        Assert.False(string.IsNullOrWhiteSpace(draft.Items[0].FairnessWarning));
    }

    [Fact]
    public async Task RevokeAllPlayerSessions_KicksOnlyPlayers_AndPreservesStaff()
    {
        var h = new Harness();

        int kicked = await h.UserSessionService.RevokeAllPlayerSessionsAsync();
        Assert.Equal(2, kicked);

        var users = await h.Users.GetAllAsync();
        Assert.Equal(2, users.Single(u => u.Username == "player_a").TokenVersion);
        Assert.Equal(4, users.Single(u => u.Username == "player_b").TokenVersion);
        Assert.Equal(2, users.Single(u => u.Username == "admin_1").TokenVersion);
        Assert.Equal(5, users.Single(u => u.Username == "mod_1").TokenVersion);
    }

    [Fact]
    public async Task FullMaintenanceFlow_DrainKick_AtomicPublishMandatoryVersion_Compensation_AndLaunch()
    {
        var h = new Harness();

        // Stage a tempo adjustment
        await h.DraftService.UpsertDraftItemAsync(new UpsertBalanceDraftItemDto
        {
            EntityType = "UNIT",
            EntityId = 101,
            Grade = 1,
            ProposedStats = new BalanceStatSnapshot
            {
                MaxHP = 300,
                Speed = 9,
                MaxSkillPoint = 4,
                DamageMultiplier = 100,
                DamageReduction = 0
            },
            TargetVersion = "0.913",
            Rationale = "Trim Slayer Speed from 10 to 9."
        }, "admin_1");

        // 1 active match currently running
        h.ActiveMatches.Add(new MatchSession { MatchId = "m1", Status = "active" });

        // Schedule maintenance
        var scheduled = await h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
        {
            Title = "Patch v0.913 Maintenance",
            NoticeMessage = "Scheduled balance patch v0.913.",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(5),
            MaxDrainMinutes = 60,
            BroadcastAdvanceNotice = true,
            TargetVersion = "0.913"
        }, "admin_1");

        Assert.Equal("SCHEDULED", scheduled.Status);

        // Start drain -> blocks login & matchmaking, pauses Gacha & Store, stays DRAINING while 1 match active
        var draining = await h.MaintenanceService.StartDrainAsync(scheduled.Id, "admin_1");
        Assert.Equal("DRAINING", draining.Status);
        Assert.True(h.ServerState.LoginBlocked);
        Assert.True(h.ServerState.MatchmakingBlocked);
        Assert.True(h.CurrentSystemConfig.MaintenanceMode);
        Assert.False(h.CurrentSystemConfig.EnableGachaSummons);
        Assert.False(h.CurrentSystemConfig.EnableTopUpStore);
        Assert.False(h.CurrentSystemConfig.EnableRankedQueue);
        Assert.False(h.CurrentSystemConfig.EnableFriendlyMatches);

        // Match finishes -> scheduler tick transitions to MAINTENANCE_ACTIVE and force-logs-out players
        h.ActiveMatches.Clear();
        await h.MaintenanceService.ProcessScheduledTransitionsAsync();

        var statusAfterDrain = await h.MaintenanceService.GetCurrentStatusAsync();
        Assert.NotNull(statusAfterDrain.ActiveCycle);
        Assert.Equal("MAINTENANCE_ACTIVE", statusAfterDrain.ActiveCycle!.Status);
        Assert.Equal(2, statusAfterDrain.ActiveCycle.KickedPlayerCount);

        // Publish Patch atomically during maintenance
        var publishResult = await h.MaintenanceService.PublishPatchDuringMaintenanceAsync(scheduled.Id, new PublishMaintenancePatchDto
        {
            TargetVersion = "0.913",
            DownloadUrl = "https://drive.google.com/file/d/example-0913/view",
            PatchNotes = "Slayer Speed 10 -> 9.",
            ApplyActiveDraft = true,
            CompensationGems = 300,
            CompensationGold = 1500
        }, "admin_1");

        // Verify mandatory update policy (MinSupportedVersion == LatestVersion)
        Assert.Equal("0.913", publishResult.GameVersion.LatestVersion);
        Assert.Equal("0.913", publishResult.GameVersion.MinSupportedVersion);
        Assert.Equal(1, publishResult.AppliedDraftItems);
        Assert.NotNull(publishResult.ArchivedSnapshot);
        Assert.Equal(2, publishResult.CompensationRecipients);

        // Verify live UnitDefinition now has Speed = 9
        var updatedUnit = (await h.Units.GetAllAsync()).Single(u => u.UId == 101);
        Assert.Equal(9, updatedUnit.StatsByGrade[0].Speed);

        // Verify players received claimable Gems mail (NOT auto-credited until they click Claim!)
        var profilesBeforeClaim = await h.Profiles.GetAllAsync();
        Assert.Equal(100, profilesBeforeClaim.Single(p => p.PlayerId == "p1").Gems);
        Assert.Equal(250, profilesBeforeClaim.Single(p => p.PlayerId == "p2").Gems);

        var p1Mails = await h.NotificationService.GetPlayerGameNotificationsAsync("p1");
        var rewardMail = p1Mails.Single(m => m.RewardGems == 300);
        Assert.False(rewardMail.IsClaimed);

        // Reading mail must NOT auto-claim Gems
        await h.NotificationService.MarkAsReadAsync("p1", rewardMail.Id);
        var p1AfterRead = (await h.Profiles.GetAllAsync()).Single(p => p.PlayerId == "p1");
        Assert.Equal(100, p1AfterRead.Gems);

        // Player explicitly claims reward -> Gems credited once, duplicate claim is idempotent
        var claimRes = await h.NotificationService.ClaimMaintenanceRewardAsync("p1", rewardMail.Id);
        Assert.True(claimRes.Success);
        Assert.False(claimRes.AlreadyClaimed);
        Assert.Equal(400, claimRes.GemsBalance);

        var dupClaim = await h.NotificationService.ClaimMaintenanceRewardAsync("p1", rewardMail.Id);
        Assert.True(dupClaim.AlreadyClaimed);
        Assert.Equal(400, dupClaim.GemsBalance);

        // Launch server -> reopens login & queue, clears maintenance mode, restores Gacha & Store, records history
        var launched = await h.MaintenanceService.LaunchServerAsync(scheduled.Id, "admin_1");
        Assert.Equal("COMPLETED", launched.Status);
        Assert.True(launched.UpdatedGameVersion);
        Assert.NotEmpty(launched.PerformedActions);
        Assert.False(h.ServerState.LoginBlocked);
        Assert.False(h.ServerState.MatchmakingBlocked);
        Assert.False(h.CurrentSystemConfig.MaintenanceMode);
        Assert.True(h.CurrentSystemConfig.EnableGachaSummons);
        Assert.True(h.CurrentSystemConfig.EnableTopUpStore);
        Assert.True(h.CurrentSystemConfig.EnableRankedQueue);
        Assert.True(h.CurrentSystemConfig.EnableFriendlyMatches);

        var history = await h.MaintenanceService.GetMaintenanceHistoryAsync();
        Assert.Single(history);
        Assert.Equal(scheduled.Id, history[0].Id);
        Assert.Contains(history[0].PerformedActions, a => a.Action == "AppliedBalanceAdjustment");
    }

    [Fact]
    public async Task MaintenanceMode_ClearsQueue_TracksLiveCounters_AndSupportsNoVersionBumpMode()
    {
        var h = new Harness();

        // Simulate 2 online players (1 in match, 1 in lobby) + 1 queued player
        h.PresenceTracker.AddConnection("p1", "conn-1");
        h.PresenceTracker.SetInMatch("p1", true);
        h.PresenceTracker.AddConnection("p2", "conn-2");
        h.WaitingQueue.Add(new MatchQueueEntry { PlayerId = "p2", Mode = "pvp" });

        var beforeStatus = await h.MaintenanceService.GetCurrentStatusAsync();
        Assert.Equal(2, beforeStatus.OnlinePlayersCount);
        Assert.Equal(1, beforeStatus.InMatchPlayersCount);
        Assert.Equal(1, beforeStatus.InLobbyPlayersCount);
        Assert.Equal(1, beforeStatus.QueuedPlayersCount);

        var scheduled = await h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
        {
            Title = "Routine Server Maintenance",
            NoticeMessage = "No client update required.",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(5),
            MaxDrainMinutes = 60,
            BroadcastAdvanceNotice = false
        }, "admin_1");

        // Start drain -> clears queue immediately and enters MAINTENANCE_ACTIVE since 0 active matches
        var started = await h.MaintenanceService.StartDrainAsync(scheduled.Id, "admin_1");
        Assert.Equal("MAINTENANCE_ACTIVE", started.Status);
        Assert.Empty(h.WaitingQueue);
        h.MatchQueueMock.Verify(q => q.ClearAllQueueAsync(), Times.Once);

        string initialVersion = (await h.VersionService.GetVersionConfigAsync()).LatestVersion;

        // Complete maintenance WITHOUT bumping version (Mode B)
        var result = await h.MaintenanceService.PublishPatchDuringMaintenanceAsync(scheduled.Id, new PublishMaintenancePatchDto
        {
            UpdateGameVersion = false,
            ResetBalanceBaseline = false,
            PatchNotes = "Completed routine DB cleanup and server restart.",
            CompensationGems = 100,
            CompensationGold = 0
        }, "admin_1");

        Assert.Equal(initialVersion, result.GameVersion.LatestVersion);
        Assert.Null(result.ArchivedSnapshot);
        Assert.Equal(2, result.CompensationRecipients);

        var notifications = await h.GameNotifications.GetAllAsync();
        Assert.Equal(2, notifications.Count); // 1 per player profile (p1, p2)
        Assert.All(notifications, n => Assert.Equal(100, n.RewardGems));
        Assert.All(notifications, n => Assert.Contains("100 Gems", n.Message));
    }

    [Fact]
    public async Task PasswordLogin_BlocksPlayersDuringMaintenance_ButAllowsAdmin()
    {
        var h = new Harness();
        h.ServerState.LoginBlocked = true;

        var rolesRepo = new InMemoryMongoRepository<AdminRoleDefinition>(AdminSecurityHelper.GetDefaultRoleDefinitions());
        var loginHistoryRepo = new InMemoryMongoRepository<AdminLoginHistory>();
        var jwtOpts = Options.Create(new JwtSettings
        {
            SecretKey = BackendTestServerFactory.TestJwtSecret,
            Issuer = BackendTestServerFactory.TestJwtIssuer,
            Audience = BackendTestServerFactory.TestJwtAudience,
            ExpiryInMinutes = 60
        });

        await h.Users.CreateAsync(new User
        {
            Username = "pw_player",
            PasswordHash = AdminSecurityHelper.HashPassword("Secret123!"),
            HasPassword = true,
            Role = "Player",
            AccountStatus = "ACTIVE"
        });
        await h.Users.CreateAsync(new User
        {
            Username = "pw_admin",
            PasswordHash = AdminSecurityHelper.HashPassword("Admin123!"),
            HasPassword = true,
            Role = "Admin",
            AccountStatus = "ACTIVE"
        });

        var authService = new AuthService(
            h.Users,
            h.Profiles,
            rolesRepo,
            h.AuditLogs,
            loginHistoryRepo,
            h.UserSessionService,
            jwtOpts,
            h.ServerState);

        var (playerResp, playerCode, _) = await authService.LoginWithContextAsync(
            new LoginDto("pw_player", "Secret123!"), "127.0.0.1", "Test");
        Assert.Null(playerResp);
        Assert.Equal(503, playerCode);

        var (adminResp, adminCode, _) = await authService.LoginWithContextAsync(
            new LoginDto("pw_admin", "Admin123!"), "127.0.0.1", "Test");
        Assert.NotNull(adminResp);
        Assert.Equal(200, adminCode);
    }

    [Fact]
    public async Task MatchmakingService_BlocksStoryAndFriendlyMatches_WhenMaintenanceBlocked()
    {
        var h = new Harness();
        h.ServerState.MatchmakingBlocked = true;

        var scopeFactoryMock = new Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
        var diagMock = new Mock<ITechnicalDiagnosticsService>();
        var matchmaker = new MatchmakingService(
            scopeFactoryMock.Object,
            Options.Create(new ServerConfig()),
            Options.Create(new JwtSettings()),
            diagMock.Object,
            h.ServerState);

        var storyMatch = await matchmaker.CreateStoryMatchAsync(h.MatchSessionMock.Object, "p1", 1, 1);
        var friendlyMatch = await matchmaker.CreateFriendlyMatchAsync(h.MatchSessionMock.Object, "p1", "p2");

        Assert.Null(storyMatch);
        Assert.Null(friendlyMatch);
    }

    [Fact]
    public async Task Scheduler_Sends24hAnd15mReminders_Idempotently()
    {
        var h = new Harness();

        // Schedule 10 minutes ahead -> should trigger 15m reminder once
        var scheduled = await h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
        {
            Title = "Patch Maintenance",
            NoticeMessage = "Scheduled maintenance soon.",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(10),
            MaxDrainMinutes = 30,
            BroadcastAdvanceNotice = false
        }, "admin_1");

        await h.MaintenanceService.ProcessScheduledTransitionsAsync();
        await h.MaintenanceService.ProcessScheduledTransitionsAsync(); // second tick must be idempotent

        var updated = await h.Cycles.GetByIdAsync(scheduled.Id);
        Assert.NotNull(updated!.Notification15mSentAtUtc);
        var notifs = await h.GameNotifications.GetAllAsync();
        Assert.Equal(2, notifs.Count); // 1 per player profile
        Assert.All(notifs, n => Assert.Contains("15 Minutes", n.Title));
        Assert.All(notifs, n => Assert.Contains("Scheduled maintenance soon.", n.Message));
    }

    [Fact]
    public async Task ShortLeadScheduleWithBroadcast_PreservesAdminCustomText_WithoutOverwriting()
    {
        var h = new Harness();

        var scheduled = await h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
        {
            Title = "Bao tri sua loi nhanh",
            NoticeMessage = "Server se bao tri trong 10 phut nua, vui long hoan thanh tran dau!",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(10),
            MaxDrainMinutes = 5,
            BroadcastAdvanceNotice = true
        }, "admin_1");

        // Scheduler tick 10s later MUST NOT overwrite Admin's custom title or message
        await h.MaintenanceService.ProcessScheduledTransitionsAsync();

        var p1Mails = await h.NotificationService.GetPlayerGameNotificationsAsync("p1");
        var mail = Assert.Single(p1Mails);
        Assert.Equal("Bao tri sua loi nhanh", mail.Title);
        Assert.Equal("Server se bao tri trong 10 phut nua, vui long hoan thanh tran dau!", mail.Message);
    }

    [Fact]
    public async Task MaintenanceWithoutVersionUpdate_PreservesCurrentVersionBalanceStats()
    {
        var h = new Harness();
        var versionBefore = await h.VersionService.GetVersionConfigAsync();
        string currentVersion = versionBefore.LatestVersion;
        DateTime baselineBefore = versionBefore.BalanceWindowStartUtc;

        // Record a real match on the current version BEFORE maintenance
        await h.AnalyticsService.RecordTelemetryAsync(new MatchUnitTelemetry
        {
            MatchId = "m_before_maint",
            PatchVersion = currentVersion,
            Mode = "PVP",
            WinnerId = "p1",
            CreatedAt = DateTime.UtcNow.AddMinutes(-5),
            Units =
            [
                new UnitTelemetryItem { PlayerId = "p1", UnitUId = 101, DamageDealt = 900, Survived = true },
                new UnitTelemetryItem { PlayerId = "p2", UnitUId = 102, DamageDealt = 400, Survived = false }
            ]
        });

        var scheduled = await h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
        {
            Title = "Routine Maintenance",
            NoticeMessage = "Quick maintenance without version bump.",
            ScheduledStartUtc = DateTime.UtcNow.AddMinutes(5),
            MaxDrainMinutes = 10,
            BroadcastAdvanceNotice = false
        }, "admin_1");

        await h.MaintenanceService.StartDrainAsync(scheduled.Id, "admin_1");

        // Even if ResetBalanceBaseline is passed as true, Mode B (no version bump) MUST NOT reset the window
        var publishRes = await h.MaintenanceService.PublishPatchDuringMaintenanceAsync(scheduled.Id, new PublishMaintenancePatchDto
        {
            UpdateGameVersion = false,
            ResetBalanceBaseline = true,
            PatchNotes = "Completed server maintenance without changing version.",
            CompensationGems = 50
        }, "admin_1");

        Assert.Equal(currentVersion, publishRes.GameVersion.LatestVersion);
        Assert.NotNull(publishRes.ArchivedSnapshot);

        await h.MaintenanceService.LaunchServerAsync(scheduled.Id, "admin_1");

        var versionAfter = await h.VersionService.GetVersionConfigAsync();
        Assert.Equal(baselineBefore, versionAfter.BalanceWindowStartUtc);

        // Balance stats ("Since Update") MUST still include matches played before maintenance!
        var statsAfter = await h.AnalyticsService.GetBalanceMetricsAsync(new BalanceAnalyticsFilterDto
        {
            PatchVersion = currentVersion,
            SinceLastUpdate = true
        });
        Assert.Equal(1, statsAfter.TotalMatches);
        Assert.NotEmpty(statsAfter.Units);
    }

    [Fact]
    public async Task ScheduledEndTime_AutoReopensServer_WhenReached()
    {
        var h = new Harness();
        var startUtc = DateTime.UtcNow.AddMinutes(-10);
        var endUtc = DateTime.UtcNow.AddMinutes(-1);

        // Validation: End time before start time must throw ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
            {
                Title = "Invalid End Time",
                ScheduledStartUtc = startUtc,
                ScheduledEndUtc = startUtc.AddMinutes(-5),
                BroadcastAdvanceNotice = false
            }, "admin_1"));

        var scheduled = await h.MaintenanceService.ScheduleMaintenanceAsync(new ScheduleMaintenanceDto
        {
            Title = "Timed Maintenance",
            NoticeMessage = "Auto-reopen test",
            ScheduledStartUtc = startUtc,
            ScheduledEndUtc = endUtc,
            MaxDrainMinutes = 5,
            BroadcastAdvanceNotice = false
        }, "admin_1");

        Assert.Equal(endUtc, scheduled.ScheduledEndUtc);

        await h.MaintenanceService.StartDrainAsync(scheduled.Id, "admin_1");
        Assert.True(h.ServerState.LoginBlocked);

        // Scheduler tick sees now >= ScheduledEndUtc and automatically reopens server
        await h.MaintenanceService.ProcessScheduledTransitionsAsync();

        Assert.False(h.ServerState.LoginBlocked);
        Assert.False(h.ServerState.MatchmakingBlocked);
        var completed = await h.Cycles.GetByIdAsync(scheduled.Id);
        Assert.Equal("COMPLETED", completed!.Status);
        Assert.Contains("Scheduled End", completed.LaunchedBy);
    }
}
