using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameInventoryApi.Controllers;
using GameInventoryApi.Hubs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using Moq;
using ActionModel = GameInventoryApi.Models.Action;

namespace GameInventoryApi.Tests.Infrastructure;

/// <summary>
/// Boots a real in-memory ASP.NET Core HTTP server hosting all GameInventoryApi Controllers,
/// real JWT Bearer authentication, real dynamic RBAC (PermissionPolicyProvider + PermissionAuthorizationHandler),
/// real JSON enum serialization, and real Business Services backed by InMemoryMongoRepository&lt;T&gt;.
/// </summary>
public sealed class BackendTestServerFactory : IDisposable
{
    public const string TestJwtSecret = "Pactkeeper_Test_JWT_Secret_Key_Must_Be_At_Least_32_Bytes_Long!";
    public const string TestJwtIssuer = "PactkeeperTestIssuer";
    public const string TestJwtAudience = "PactkeeperTestAudience";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public TestServer Server { get; }
    public HttpClient Client { get; }

    // Exposed in-memory stores for deterministic test setup and post-request assertions
    public InMemoryMongoRepository<User> Users { get; } = new();
    public InMemoryMongoRepository<PlayerProfile> Profiles { get; } = new();
    public InMemoryMongoRepository<TeamLoadoutDocument> Loadouts { get; } = new();
    public InMemoryMongoRepository<UnitDefinition> UnitDefs { get; } = new();
    public InMemoryMongoRepository<WeaponDefinition> WeaponDefs { get; } = new();
    public InMemoryMongoRepository<TrinketDefinition> TrinketDefs { get; } = new();
    public InMemoryMongoRepository<ClassDefinition> ClassDefs { get; } = new();
    public InMemoryMongoRepository<SkillDefinition> SkillDefs { get; } = new();
    public InMemoryMongoRepository<GachaBanner> Banners { get; } = new();
    public InMemoryMongoRepository<GachaResult> GachaResults { get; } = new();
    public InMemoryMongoRepository<Shop> Shops { get; } = new();
    public InMemoryMongoRepository<ShopPurchaseRecord> ShopRecords { get; } = new();
    public InMemoryMongoRepository<TopUpPack> TopUpPacks { get; } = new();
    public InMemoryMongoRepository<PurchaseOrder> PurchaseOrders { get; } = new();
    public InMemoryMongoRepository<RewardRule> RewardRules { get; } = new();
    public InMemoryMongoRepository<RewardProgress> RewardProgresses { get; } = new();
    public InMemoryMongoRepository<StoryProgress> StoryProgresses { get; } = new();
    public InMemoryMongoRepository<ChapterConfig> ChapterConfigs { get; } = new();
    public InMemoryMongoRepository<GameEventConfig> EventConfigs { get; } = new();
    public InMemoryMongoRepository<PlayerEventProgress> EventProgresses { get; } = new();
    public InMemoryMongoRepository<SupportTicket> SupportTickets { get; } = new();
    public InMemoryMongoRepository<Friendship> Friendships { get; } = new();
    public InMemoryMongoRepository<FriendlyMatchInvite> FriendlyInvites { get; } = new();
    public InMemoryMongoRepository<Notification> Notifications { get; } = new();
    public InMemoryMongoRepository<GameNotification> GameNotifications { get; } = new();
    public InMemoryMongoRepository<ActionModel> Actions { get; } = new();
    public InMemoryMongoRepository<AdminRoleDefinition> AdminRoles { get; } = new(AdminSecurityHelper.GetDefaultRoleDefinitions());
    public InMemoryMongoRepository<AdminAuditLog> AuditLogs { get; } = new();
    public InMemoryMongoRepository<AdminLoginHistory> LoginHistory { get; } = new();
    public InMemoryMongoRepository<MatchUnitTelemetry> Telemetry { get; } = new();
    public InMemoryMongoRepository<MatchHistory> MatchHistories { get; } = new();
    public Mock<IMatchSessionService> MatchSessionsMock { get; } = new();
    public InMemoryMongoRepository<BalanceVersionSnapshot> BalanceSnapshots { get; } = new();
    public InMemoryMongoRepository<BalancePatchDraft> BalanceDrafts { get; } = new();
    public InMemoryMongoRepository<MaintenanceCycle> MaintenanceCycles { get; } = new();
    public InMemoryMongoRepository<GameVersionConfig> GameVersions { get; } = new();

    public ServerState ServerState { get; } = new();
    public SystemConfig CurrentSystemConfig { get; } = new();
    public ApiTelemetryTracker TelemetryTracker { get; } = new();

    public BackendTestServerFactory()
    {
        SeedCoreTestCatalog();

        var configDict = new Dictionary<string, string?>
        {
            ["JwtSettings:SecretKey"] = TestJwtSecret,
            ["JwtSettings:Issuer"] = TestJwtIssuer,
            ["JwtSettings:Audience"] = TestJwtAudience,
            ["JwtSettings:ExpiryInMinutes"] = "60",
            ["PayOS:ClientId"] = "YOUR_PAYOS_CLIENT_ID",
            ["PayOS:ApiKey"] = "YOUR_PAYOS_API_KEY",
            ["PayOS:ChecksumKey"] = "YOUR_PAYOS_CHECKSUM_KEY"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configDict)
            .Build();

        var hostBuilder = new WebHostBuilder()
            .UseConfiguration(configuration)
            .ConfigureServices(services =>
            {
                services.AddSingleton<IConfiguration>(configuration);
                services.Configure<JwtSettings>(configuration.GetSection("JwtSettings"));
                services.Configure<GoogleSettings>(configuration.GetSection("GoogleSettings"));
                services.Configure<SteamSettings>(configuration.GetSection("SteamSettings"));
                services.Configure<ServerConfig>(configuration.GetSection("ServerConfig"));

                services.AddSingleton(ServerState);
                services.AddSingleton(TelemetryTracker);
                services.AddSingleton<IUserPresenceTracker, UserPresenceTracker>();

                // Mocked non-HTTP side-effect dependencies (SignalR hubs & diagnostics)
                var supportHubMock = new Mock<IHubContext<SupportHub>>();
                var supportClientsMock = new Mock<IHubClients>();
                var clientProxyMock = new Mock<IClientProxy>();
                clientProxyMock
                    .Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                    .Returns(Task.CompletedTask);
                supportClientsMock.Setup(c => c.Group(It.IsAny<string>())).Returns(clientProxyMock.Object);
                supportClientsMock.Setup(c => c.All).Returns(clientProxyMock.Object);
                supportHubMock.Setup(h => h.Clients).Returns(supportClientsMock.Object);
                services.AddSingleton(supportHubMock.Object);

                var lobbyHubMock = new Mock<IHubContext<LobbyHub>>();
                var lobbyClientsMock = new Mock<IHubClients>();
                lobbyClientsMock.Setup(c => c.Group(It.IsAny<string>())).Returns(clientProxyMock.Object);
                lobbyClientsMock.Setup(c => c.All).Returns(clientProxyMock.Object);
                lobbyHubMock.Setup(h => h.Clients).Returns(lobbyClientsMock.Object);
                services.AddSingleton(lobbyHubMock.Object);

                var diagMock = new Mock<ITechnicalDiagnosticsService>();
                diagMock.Setup(d => d.LogAsync(
                        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                        It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<long?>(),
                        It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<string?>()))
                    .Returns(Task.CompletedTask);
                diagMock.Setup(d => d.GetEventsAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int>()))
                    .ReturnsAsync(new List<TechnicalDiagnosticEvent>());
                diagMock.Setup(d => d.GetSummaryAsync(It.IsAny<int>()))
                    .ReturnsAsync((int hours) => new TechnicalDiagnosticsSummaryDto(hours, 0, 0, 0, 0, 0, 0, TelemetryTracker.GetSnapshot(8)));
                services.AddSingleton(diagMock.Object);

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
                sysConfigMock.Setup(s => s.GetUnlockedGamePorts(It.IsAny<SystemConfig>())).Returns(new List<int> { 7777, 7778 });
                services.AddSingleton(sysConfigMock.Object);

                var matchQueueMock = new Mock<IMatchQueueService>();
                matchQueueMock.Setup(q => q.GetWaitingPlayersAsync()).ReturnsAsync(new List<MatchQueueEntry>());
                matchQueueMock.Setup(q => q.ClearAllQueueAsync()).Returns(Task.CompletedTask);
                services.AddSingleton(matchQueueMock.Object);

                // In-memory repositories
                services.AddSingleton<IMongoRepository<User>>(Users);
                services.AddSingleton<IMongoRepository<PlayerProfile>>(Profiles);
                services.AddSingleton<IMongoRepository<TeamLoadoutDocument>>(Loadouts);
                services.AddSingleton<IMongoRepository<UnitDefinition>>(UnitDefs);
                services.AddSingleton<IMongoRepository<WeaponDefinition>>(WeaponDefs);
                services.AddSingleton<IMongoRepository<TrinketDefinition>>(TrinketDefs);
                services.AddSingleton<IMongoRepository<ClassDefinition>>(ClassDefs);
                services.AddSingleton<IMongoRepository<SkillDefinition>>(SkillDefs);
                services.AddSingleton<IMongoRepository<GachaBanner>>(Banners);
                services.AddSingleton<IMongoRepository<GachaResult>>(GachaResults);
                services.AddSingleton<IMongoRepository<Shop>>(Shops);
                services.AddSingleton<IMongoRepository<ShopPurchaseRecord>>(ShopRecords);
                services.AddSingleton<IMongoRepository<TopUpPack>>(TopUpPacks);
                services.AddSingleton<IMongoRepository<PurchaseOrder>>(PurchaseOrders);
                services.AddSingleton<IMongoRepository<RewardRule>>(RewardRules);
                services.AddSingleton<IMongoRepository<RewardProgress>>(RewardProgresses);
                services.AddSingleton<IMongoRepository<StoryProgress>>(StoryProgresses);
                services.AddSingleton<IMongoRepository<ChapterConfig>>(ChapterConfigs);
                services.AddSingleton<IMongoRepository<GameEventConfig>>(EventConfigs);
                services.AddSingleton<IMongoRepository<PlayerEventProgress>>(EventProgresses);
                services.AddSingleton<IMongoRepository<SupportTicket>>(SupportTickets);
                services.AddSingleton<IMongoRepository<Friendship>>(Friendships);
                services.AddSingleton<IMongoRepository<FriendlyMatchInvite>>(FriendlyInvites);
                services.AddSingleton<IMongoRepository<Notification>>(Notifications);
                services.AddSingleton<IMongoRepository<GameNotification>>(GameNotifications);
                services.AddSingleton<IMongoRepository<ActionModel>>(Actions);
                services.AddSingleton<IMongoRepository<AdminRoleDefinition>>(AdminRoles);
                services.AddSingleton<IMongoRepository<AdminAuditLog>>(AuditLogs);
                services.AddSingleton<IMongoRepository<AdminLoginHistory>>(LoginHistory);
                services.AddSingleton<IMongoRepository<MatchUnitTelemetry>>(Telemetry);
                services.AddSingleton<IMongoRepository<MatchHistory>>(MatchHistories);
                services.AddSingleton<IMongoRepository<BalanceVersionSnapshot>>(BalanceSnapshots);
                services.AddSingleton<IMongoRepository<BalancePatchDraft>>(BalanceDrafts);
                services.AddSingleton<IMongoRepository<MaintenanceCycle>>(MaintenanceCycles);
                services.AddSingleton<IMongoRepository<GameVersionConfig>>(GameVersions);

                // Real RBAC & Auth infrastructure (backed by in-memory Users + AdminRoles)
                services.AddSingleton<IRolePermissionCache>(_ => new InMemoryRolePermissionCache(Users, AdminRoles));
                services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
                services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

                // Real Application Services
                services.AddScoped<IUnitDefinitionService, UnitDefinitionService>();
                services.AddScoped<ISkillDefinitionService, SkillDefinitionService>();
                services.AddScoped<IClassDefinitionService, ClassDefinitionService>();
                services.AddScoped<IWeaponDefinitionService, WeaponDefinitionService>();
                services.AddScoped<ITrinketDefinitionService, TrinketDefinitionService>();
                services.AddScoped<IChapterConfigService, ChapterConfigService>();
                services.AddScoped<IStoryProgressService, StoryProgressService>();
                services.AddScoped<IPlayerProfileService, PlayerProfileService>();
                services.AddScoped<ITeamLoadoutService, TeamLoadoutService>();
                services.AddScoped<IRankingService, RankingService>();
                services.AddScoped<IPurchaseOrderService, PurchaseOrderService>();
                services.AddScoped<ITopUpPackService, TopUpPackService>();
                services.AddScoped<INotificationService, NotificationService>();
                services.AddScoped<IGameNotificationService, GameNotificationService>();
                services.AddScoped<ISupportTicketService, SupportTicketService>();
                services.AddScoped<IFriendshipService, FriendshipService>();
                services.AddScoped<IFriendlyInviteService, FriendlyInviteService>();
                var matchSessionMock = MatchSessionsMock;
                matchSessionMock.Setup(m => m.GetAllAsync()).ReturnsAsync(new List<MatchSession>());
                matchSessionMock.Setup(m => m.GetAllByPlayerIdAsync(It.IsAny<string>())).ReturnsAsync(new List<MatchSession>());
                matchSessionMock.Setup(m => m.EndAllMatchesAsync()).Returns(Task.CompletedTask);
                services.AddSingleton(matchSessionMock.Object);
                services.AddSingleton<MatchmakingService>();
                services.AddScoped<IGachaBannerService, GachaBannerService>();
                services.AddScoped<IGachaService, GachaService>();
                services.AddScoped<IShopService, ShopService>();
                services.AddScoped<IActionService, ActionService>();
                services.AddScoped<IRewardEvaluationService, RewardEvaluationService>();
                services.AddScoped<IRewardRuleService, RewardRuleService>();
                services.AddScoped<IRewardProgressService, RewardProgressService>();
                services.AddScoped<IGameEventService, GameEventService>();
                services.AddScoped<IAdminSecurityService, AdminSecurityService>();
                services.AddScoped<IAuthService, AuthService>();
                services.AddScoped<IUserSessionService, UserSessionService>();
                services.AddScoped<IMatchHistoryService, MatchHistoryService>();
                services.AddScoped<IGameVersionService, GameVersionService>();
                services.AddScoped<IBalanceAnalyticsService, BalanceAnalyticsService>();
                services.AddScoped<IBalanceDraftService, BalanceDraftService>();
                services.AddScoped<IMaintenanceWorkflowService, MaintenanceWorkflowService>();
                services.AddScoped<IGoogleAuthService, GoogleAuthService>();
                services.AddHttpClient<ISteamAuthService, SteamAuthService>();

                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options =>
                    {
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidateIssuer = true,
                            ValidateAudience = true,
                            ValidateLifetime = true,
                            ValidateIssuerSigningKey = true,
                            ValidIssuer = TestJwtIssuer,
                            ValidAudience = TestJwtAudience,
                            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtSecret))
                        };
                        options.Events = new JwtBearerEvents
                        {
                            OnTokenValidated = async context =>
                            {
                                var playerId = context.Principal?.FindFirst("PlayerId")?.Value
                                    ?? context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                                var versionClaim = context.Principal?.FindFirst("tv")?.Value;
                                if (string.IsNullOrEmpty(playerId) || !int.TryParse(versionClaim, out var tokenVersion))
                                {
                                    context.Fail("session_invalid");
                                    return;
                                }

                                var sessions = context.HttpContext.RequestServices.GetRequiredService<IUserSessionService>();
                                if (!await sessions.IsCurrentSessionAsync(playerId, tokenVersion))
                                    context.Fail("session_replaced");
                            },
                            OnChallenge = async context =>
                            {
                                if (context.AuthenticateFailure?.Message != "session_replaced") return;

                                context.HandleResponse();
                                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                context.Response.ContentType = "application/json";
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    code = "session_replaced",
                                    message = "Your account is logged in somewhere else"
                                });
                            }
                        };
                    });

                services.AddAuthorization();
                services.AddControllers()
                    .AddApplicationPart(typeof(AuthController).Assembly)
                    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                // Mirror Program.cs backward-compatible 426 client version gate
                app.Use(async (context, next) =>
                {
                    var clientVersionRaw = context.Request.Headers["X-Client-Version"].FirstOrDefault()?.Trim();
                    if (!string.IsNullOrEmpty(clientVersionRaw))
                    {
                        var path = context.Request.Path.Value ?? string.Empty;
                        bool isBypassPath =
                            path.StartsWith("/api/system", StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith("/hubs", StringComparison.OrdinalIgnoreCase);

                        bool isStaffOrServer = context.User?.Identity?.IsAuthenticated == true &&
                            !string.Equals(
                                AdminSecurityHelper.NormalizeRoleName(context.User.FindFirst(ClaimTypes.Role)?.Value ?? "Player"),
                                "Player",
                                StringComparison.OrdinalIgnoreCase);

                        if (!isBypassPath && !isStaffOrServer)
                        {
                            var versionSvc = context.RequestServices.GetRequiredService<IGameVersionService>();
                            var cfg = await versionSvc.GetVersionConfigAsync();
                            if (!string.IsNullOrWhiteSpace(cfg.MinSupportedVersion) &&
                                CompareVersionStrings(clientVersionRaw, cfg.MinSupportedVersion) < 0)
                            {
                                context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                                context.Response.ContentType = "application/json";
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    code = "client_update_required",
                                    message = "A newer version of PactKeeper is required to play.",
                                    minSupportedVersion = cfg.MinSupportedVersion,
                                    latestVersion = cfg.LatestVersion,
                                    downloadUrl = cfg.DownloadUrl
                                });
                                return;
                            }
                        }
                    }
                    await next();
                });
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            });

        Server = new TestServer(hostBuilder);
        Client = Server.CreateClient();
    }

    private void SeedCoreTestCatalog()
    {
        // Minimal class/weapon/trinket/unit definitions matching SeedData IDs
        ClassDefs.CreateAsync(new ClassDefinition { ClassId = 1, Name = "Assassin", MovementSkillId = 1001, ClassSkillId = 3001 }).Wait();
        ClassDefs.CreateAsync(new ClassDefinition { ClassId = 2, Name = "Tank", MovementSkillId = 1002, ClassSkillId = 3002 }).Wait();
        ClassDefs.CreateAsync(new ClassDefinition { ClassId = 3, Name = "Warrior", MovementSkillId = 1003, ClassSkillId = 3003 }).Wait();

        WeaponDefs.CreateAsync(new WeaponDefinition { WeaponId = 1, Name = "Basic Dagger", ClassId = 1, SkillId = 2001, GivenAtRegister = true }).Wait();
        WeaponDefs.CreateAsync(new WeaponDefinition { WeaponId = 2, Name = "Basic Shield", ClassId = 2, SkillId = 2002, GivenAtRegister = true }).Wait();
        WeaponDefs.CreateAsync(new WeaponDefinition { WeaponId = 7, Name = "Sharp Dagger", ClassId = 1, SkillId = 2001 }).Wait();

        TrinketDefs.CreateAsync(new TrinketDefinition { TrinketId = 1, Name = "Leather Boots", SkillId = 4001, GivenAtRegister = true }).Wait();
        TrinketDefs.CreateAsync(new TrinketDefinition { TrinketId = 5, Name = "Steel Heels", SkillId = 4001 }).Wait();

        UnitDefs.CreateAsync(new UnitDefinition { UId = 1, UnitName = "Assassin", ClassIds = [1], PassiveSkillId = 5001, GivenAtRegister = true, StatsByGrade = [new UnitGradeStats { Grade = 1, MaxHP = 6, MaxSkillPoint = 3, Speed = 135 }] }).Wait();
        UnitDefs.CreateAsync(new UnitDefinition { UId = 2, UnitName = "Tank", ClassIds = [2], PassiveSkillId = 5002, GivenAtRegister = true, StatsByGrade = [new UnitGradeStats { Grade = 1, MaxHP = 10, MaxSkillPoint = 3, Speed = 100 }] }).Wait();
        UnitDefs.CreateAsync(new UnitDefinition { UId = 3, UnitName = "Warrior", ClassIds = [3], PassiveSkillId = 5003, GivenAtRegister = true, StatsByGrade = [new UnitGradeStats { Grade = 1, MaxHP = 8, MaxSkillPoint = 3, Speed = 115 }] }).Wait();

        GameVersions.CreateAsync(new GameVersionConfig
        {
            LatestVersion = "0.911",
            MinSupportedVersion = "0.900",
            UpdatedAt = DateTime.UtcNow.AddDays(-2),
            BalanceWindowStartUtc = DateTime.UtcNow.AddDays(-2),
            ReleaseHistory =
            [
                new GameVersionReleaseEntry { Version = "0.910", ReleasedAtUtc = DateTime.UtcNow.AddDays(-10), EndedAtUtc = DateTime.UtcNow.AddDays(-2) },
                new GameVersionReleaseEntry { Version = "0.911", ReleasedAtUtc = DateTime.UtcNow.AddDays(-2), EndedAtUtc = null }
            ]
        }).Wait();

        // Seed Chapter 0 (12 puzzles + 3 menu/dialogue scenes) & Chapter 1 (5 story battles) matching SeedData
        var ch0Scenes = new List<SceneConfig> { new() { SceneId = 0, Type = SceneType.Cutscene, AutoResume = true, AutoAdvance = true } };
        for (int i = 1; i <= 12; i++)
            ch0Scenes.Add(new SceneConfig { SceneId = i, Type = SceneType.Battle, MapId = $"MD_PVE_C0S{i}", AutoResume = true, AutoAdvance = true });
        for (int i = 13; i <= 15; i++)
            ch0Scenes.Add(new SceneConfig { SceneId = i, Type = SceneType.Dialogue, AutoResume = true, AutoAdvance = true });
        ChapterConfigs.CreateAsync(new ChapterConfig { ChapterId = 0, Title = "Chapter 0 - Prologue", Scenes = ch0Scenes }).Wait();

        var ch1Scenes = new List<SceneConfig>();
        for (int i = 1; i <= 5; i++)
            ch1Scenes.Add(new SceneConfig { SceneId = i, Type = SceneType.Battle, MapId = $"MD_PVE_C1S{i}", AutoResume = false, AutoAdvance = true });
        ChapterConfigs.CreateAsync(new ChapterConfig { ChapterId = 1, Title = "Chapter 1 - The First March", Scenes = ch1Scenes }).Wait();
    }

    private static int CompareVersionStrings(string left, string right)
    {
        var lParts = left.Trim().TrimStart('v', 'V').Split('.');
        var rParts = right.Trim().TrimStart('v', 'V').Split('.');
        int len = Math.Max(lParts.Length, rParts.Length);
        for (int i = 0; i < len; i++)
        {
            int lv = i < lParts.Length && int.TryParse(lParts[i], out var lp) ? lp : 0;
            int rv = i < rParts.Length && int.TryParse(rParts[i], out var rp) ? rp : 0;
            if (lv != rv) return lv.CompareTo(rv);
        }
        return 0;
    }

    public HttpClient CreateAuthenticatedClient(string userId, string username, string role, string? playerId = null)
    {
        var user = Users.GetByIdAsync(userId).GetAwaiter().GetResult();
        if (user == null)
        {
            user = new User { Id = userId, Username = username, Role = role };
            Users.CreateAsync(user).GetAwaiter().GetResult();
        }

        var token = GenerateJwt(userId, username, role, playerId ?? userId, user.TokenVersion);
        var client = Server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static string GenerateJwt(string userId, string username, string role, string? playerId = null, int tokenVersion = 0)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, username),
            new(ClaimTypes.Role, role),
            new("sub", userId),
            new("PlayerId", playerId ?? userId),
            new("tv", tokenVersion.ToString())
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            issuer: TestJwtIssuer,
            audience: TestJwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    public (User User, PlayerProfile Profile) SeedPlayer(string username, int gems = 2000, int rating = 150, int level = 5, string? password = "Password123!")
    {
        var id = ObjectId.GenerateNewId().ToString();
        var user = new User
        {
            Id = id,
            Username = username,
            Role = "Player",
            AccountStatus = "ACTIVE",
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword(password ?? "Password123!")
        };
        Users.CreateAsync(user).Wait();

        var profile = new PlayerProfile
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PlayerId = id,
            Username = username,
            Gems = gems,
            Rating = rating,
            Level = level,
            OnboardingStage = "Completed",
            OwnedUnits =
            [
                new OwnedUnit { OwnedUnitId = $"u1-{id[..6]}", UnitDefinitionUId = 1, Grade = 1, UnlockedClassIds = [1], EquippedMovementSkillId = 1001, EquippedClassSkillId = 3001 },
                new OwnedUnit { OwnedUnitId = $"u2-{id[..6]}", UnitDefinitionUId = 2, Grade = 1, UnlockedClassIds = [2], EquippedMovementSkillId = 1002, EquippedClassSkillId = 3002 }
            ],
            OwnedWeapons =
            [
                new OwnedWeapon { OwnedWeaponId = $"w1-{id[..6]}", WeaponDefinitionId = 1 },
                new OwnedWeapon { OwnedWeaponId = $"w2-{id[..6]}", WeaponDefinitionId = 2 }
            ],
            OwnedTrinkets =
            [
                new OwnedTrinket { OwnedTrinketId = $"t1-{id[..6]}", TrinketDefinitionId = 1 }
            ]
        };
        Profiles.CreateAsync(profile).Wait();
        return (user, profile);
    }

    public User SeedStaff(string username, string role, string password = "StaffPass123!", string status = "ACTIVE", bool isBanned = false)
    {
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Username = username,
            Role = role,
            AccountStatus = status,
            IsBanned = isBanned,
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword(password)
        };
        Users.CreateAsync(user).Wait();
        return user;
    }

    public void Dispose()
    {
        Client.Dispose();
        Server.Dispose();
    }

    private sealed class InMemoryRolePermissionCache(
        InMemoryMongoRepository<User> users,
        InMemoryMongoRepository<AdminRoleDefinition> roles) : IRolePermissionCache
    {
        public async Task<HashSet<string>> GetEffectivePermissionsAsync(string? userId, string? roleClaim)
        {
            var allRoles = await roles.GetAllAsync();
            User? user = !string.IsNullOrWhiteSpace(userId) ? await users.GetByIdAsync(userId) : null;
            user ??= new User { Role = roleClaim ?? string.Empty };
            var resolved = AdminSecurityHelper.ResolveEffectivePermissions(user, allRoles);
            return new HashSet<string>(resolved, StringComparer.OrdinalIgnoreCase);
        }

        public void Invalidate() { }
    }
}
