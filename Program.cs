using GameInventoryApi.Data;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using GameInventoryApi.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using System.Text;

BsonSerializer.RegisterSerializer(new EnumSerializer<RewardType>(BsonType.String));
BsonSerializer.RegisterSerializer(new EnumSerializer<PullType>(BsonType.String));
BsonSerializer.RegisterSerializer(new EnumSerializer<SceneType>(BsonType.String));
BsonSerializer.RegisterSerializer(new EnumSerializer<PurchaseLimitReset>(BsonType.String));


// Action.Facts is a Dictionary<string, object> (int/bool/string values) — the default ObjectSerializer
// blocks deserializing arbitrary CLR types, so explicitly allow the primitives we actually store.
BsonSerializer.RegisterSerializer(new ObjectSerializer(type =>
    ObjectSerializer.DefaultAllowedTypes(type) || type == typeof(int) || type == typeof(bool) || type == typeof(string)));

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<MongoDbSettings>(builder.Configuration.GetSection("MongoDbSettings"));
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("JwtSettings"));
builder.Services.Configure<ServerConfig>(builder.Configuration.GetSection("ServerConfig"));

builder.Services.AddSingleton<IMongoDatabase>(sp =>
{
    var settings = sp.GetRequiredService<IOptions<MongoDbSettings>>().Value;
    var client = new MongoClient(settings.ConnectionString);
    return client.GetDatabase(settings.DatabaseName);
});

builder.Services.AddSingleton<IGridFSBucket>(sp =>
    new GridFSBucket(sp.GetRequiredService<IMongoDatabase>(), new GridFSBucketOptions
    {
        BucketName = "support_attachments"
    }));

builder.Services.AddSingleton<ServerState>();
builder.Services.AddSingleton<ApiTelemetryTracker>();
builder.Services.AddSingleton<ITechnicalDiagnosticsService, TechnicalDiagnosticsService>();
builder.Services.AddSingleton<IRolePermissionCache, RolePermissionCache>();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionAuthorizationHandler>();

builder.Services.AddScoped<IMongoRepository<PlayerProfile>>(sp =>
    new MongoRepository<PlayerProfile>(sp.GetRequiredService<IMongoDatabase>(), "PlayerProfiles"));

builder.Services.AddScoped<IMongoRepository<User>>(sp =>
    new MongoRepository<User>(sp.GetRequiredService<IMongoDatabase>(), "Users"));

builder.Services.AddScoped<IMongoRepository<TeamLoadoutDocument>>(sp =>
    new MongoRepository<TeamLoadoutDocument>(sp.GetRequiredService<IMongoDatabase>(), "TeamLoadouts"));

builder.Services.AddScoped<IMongoRepository<MatchSession>>(sp =>
new MongoRepository<MatchSession>(sp.GetRequiredService<IMongoDatabase>(), "MatchSessions"));

builder.Services.AddScoped<IMongoRepository<MatchHistory>>(sp =>
    new MongoRepository<MatchHistory>(sp.GetRequiredService<IMongoDatabase>(), "MatchHistory"));

builder.Services.AddScoped<IMongoRepository<MatchUnitTelemetry>>(sp =>
    new MongoRepository<MatchUnitTelemetry>(sp.GetRequiredService<IMongoDatabase>(), "MatchUnitTelemetry"));

builder.Services.AddScoped<IMongoRepository<BalanceVersionSnapshot>>(sp =>
    new MongoRepository<BalanceVersionSnapshot>(sp.GetRequiredService<IMongoDatabase>(), "BalanceVersionSnapshots"));

builder.Services.AddScoped<IMongoRepository<BalancePatchDraft>>(sp =>
    new MongoRepository<BalancePatchDraft>(sp.GetRequiredService<IMongoDatabase>(), "BalancePatchDrafts"));

builder.Services.AddScoped<IMongoRepository<MaintenanceCycle>>(sp =>
    new MongoRepository<MaintenanceCycle>(sp.GetRequiredService<IMongoDatabase>(), "MaintenanceCycles"));

builder.Services.AddScoped<IMongoRepository<GameVersionConfig>>(sp =>
    new MongoRepository<GameVersionConfig>(sp.GetRequiredService<IMongoDatabase>(), "GameVersionConfigs"));

builder.Services.AddScoped<IMongoRepository<MatchQueueEntry>>(sp =>
    new MongoRepository<MatchQueueEntry>(sp.GetRequiredService<IMongoDatabase>(), "MatchQueue"));

builder.Services.AddScoped<IMongoRepository<PurchaseOrder>>(sp =>
    new MongoRepository<PurchaseOrder>(sp.GetRequiredService<IMongoDatabase>(), "PurchaseOrders"));

builder.Services.AddScoped<IMongoRepository<Notification>>(sp =>
    new MongoRepository<Notification>(sp.GetRequiredService<IMongoDatabase>(), "Notifications"));

builder.Services.AddScoped<IMongoRepository<GameNotification>>(sp =>
    new MongoRepository<GameNotification>(sp.GetRequiredService<IMongoDatabase>(), "GameNotifications"));

builder.Services.AddScoped<IMongoRepository<SupportMessage>>(sp =>
    new MongoRepository<SupportMessage>(sp.GetRequiredService<IMongoDatabase>(), "SupportMessages"));

builder.Services.AddScoped<IMongoRepository<SupportTicket>>(sp =>
    new MongoRepository<SupportTicket>(sp.GetRequiredService<IMongoDatabase>(), "SupportTickets"));

builder.Services.AddScoped<IMongoRepository<ChatMessage>>(sp =>
    new MongoRepository<ChatMessage>(sp.GetRequiredService<IMongoDatabase>(), "ChatMessages"));

builder.Services.AddScoped<IMongoRepository<TopUpPack>>(sp =>
    new MongoRepository<TopUpPack>(sp.GetRequiredService<IMongoDatabase>(), "TopUpPacks"));

builder.Services.AddScoped<IMongoRepository<UnitDefinition>>(sp =>
    new MongoRepository<UnitDefinition>(sp.GetRequiredService<IMongoDatabase>(), "UnitDefinitions"));

builder.Services.AddScoped<IMongoRepository<SkillDefinition>>(sp =>
    new MongoRepository<SkillDefinition>(sp.GetRequiredService<IMongoDatabase>(), "SkillDefinitions"));

builder.Services.AddScoped<IMongoRepository<ClassDefinition>>(sp =>
    new MongoRepository<ClassDefinition>(sp.GetRequiredService<IMongoDatabase>(), "ClassDefinitions"));

builder.Services.AddScoped<IMongoRepository<WeaponDefinition>>(sp =>
    new MongoRepository<WeaponDefinition>(sp.GetRequiredService<IMongoDatabase>(), "WeaponDefinitions"));

builder.Services.AddScoped<IMongoRepository<TrinketDefinition>>(sp =>
    new MongoRepository<TrinketDefinition>(sp.GetRequiredService<IMongoDatabase>(), "TrinketDefinitions"));

builder.Services.AddScoped<IUnitDefinitionService, UnitDefinitionService>();
builder.Services.AddScoped<ISkillDefinitionService, SkillDefinitionService>();
builder.Services.AddScoped<IClassDefinitionService, ClassDefinitionService>();
builder.Services.AddScoped<IWeaponDefinitionService, WeaponDefinitionService>();
builder.Services.AddScoped<ITrinketDefinitionService, TrinketDefinitionService>();

builder.Services.AddScoped<IMatchQueueService, MatchQueueService>();
builder.Services.AddSingleton<MatchmakingService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchmakingService>());

builder.Services.AddScoped<ITeamLoadoutService, TeamLoadoutService>();

builder.Services.AddScoped<IMatchSessionService, MatchSessionService>();
builder.Services.AddScoped<IMatchHistoryService, MatchHistoryService>();
builder.Services.AddScoped<IPlayerProfileService, PlayerProfileService>();
builder.Services.AddScoped<IRankingService, RankingService>();
builder.Services.AddScoped<IPurchaseOrderService, PurchaseOrderService>();
builder.Services.AddScoped<ITopUpPackService, TopUpPackService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IGameNotificationService, GameNotificationService>();
builder.Services.AddScoped<ISupportService, SupportService>();
builder.Services.AddScoped<ISupportTicketService, SupportTicketService>();
builder.Services.AddScoped<IChatMessageService, ChatMessageService>();

builder.Services.AddSingleton<IUserPresenceTracker, UserPresenceTracker>();
builder.Services.AddScoped<IMongoRepository<Friendship>>(sp =>
    new MongoRepository<Friendship>(sp.GetRequiredService<IMongoDatabase>(), "Friendships"));
builder.Services.AddScoped<IMongoRepository<FriendlyMatchInvite>>(sp =>
    new MongoRepository<FriendlyMatchInvite>(sp.GetRequiredService<IMongoDatabase>(), "FriendlyMatchInvites"));
builder.Services.AddScoped<IFriendshipService, FriendshipService>();
builder.Services.AddScoped<IFriendlyInviteService, FriendlyInviteService>();

builder.Services.AddScoped<IMongoRepository<GachaBanner>>(sp =>
    new MongoRepository<GachaBanner>(sp.GetRequiredService<IMongoDatabase>(), "GachaBanners"));
builder.Services.AddScoped<IGachaBannerService, GachaBannerService>();
builder.Services.AddScoped<IGachaService, GachaService>();
builder.Services.AddScoped<IMongoRepository<Shop>>(sp =>
    new MongoRepository<Shop>(sp.GetRequiredService<IMongoDatabase>(), "Shops"));
builder.Services.AddScoped<IMongoRepository<ShopPurchaseRecord>>(sp =>
    new MongoRepository<ShopPurchaseRecord>(sp.GetRequiredService<IMongoDatabase>(), "ShopPurchaseRecords"));
builder.Services.AddScoped<IShopService, ShopService>();
builder.Services.AddScoped<IMongoRepository<ChapterConfig>>(sp =>
    new MongoRepository<ChapterConfig>(sp.GetRequiredService<IMongoDatabase>(), "ChapterConfigs"));
builder.Services.AddScoped<IChapterConfigService, ChapterConfigService>();


builder.Services.AddScoped<IMongoRepository<StoryProgress>>(sp =>
    new MongoRepository<StoryProgress>(sp.GetRequiredService<IMongoDatabase>(), "StoryProgress"));
builder.Services.AddScoped<IStoryProgressService, StoryProgressService>();

builder.Services.AddScoped<IMongoRepository<GameInventoryApi.Models.Action>>(sp =>
    new MongoRepository<GameInventoryApi.Models.Action>(sp.GetRequiredService<IMongoDatabase>(), "Actions"));
builder.Services.AddScoped<IMongoRepository<RewardRule>>(sp =>
    new MongoRepository<RewardRule>(sp.GetRequiredService<IMongoDatabase>(), "RewardRules"));
builder.Services.AddScoped<IMongoRepository<RewardProgress>>(sp =>
    new MongoRepository<RewardProgress>(sp.GetRequiredService<IMongoDatabase>(), "RewardProgress"));
builder.Services.AddScoped<IMongoRepository<GachaResult>>(sp =>
    new MongoRepository<GachaResult>(sp.GetRequiredService<IMongoDatabase>(), "GachaResults"));
builder.Services.AddScoped<IActionService, ActionService>();
builder.Services.AddScoped<IRewardEvaluationService, RewardEvaluationService>();
builder.Services.AddScoped<IRewardRuleService, RewardRuleService>();
builder.Services.AddScoped<IRewardProgressService, RewardProgressService>();

builder.Services.AddScoped<IMongoRepository<AdminRoleDefinition>>(sp =>
    new MongoRepository<AdminRoleDefinition>(sp.GetRequiredService<IMongoDatabase>(), "AdminRoles"));
builder.Services.AddScoped<IMongoRepository<AdminAuditLog>>(sp =>
    new MongoRepository<AdminAuditLog>(sp.GetRequiredService<IMongoDatabase>(), "AdminAuditLogs"));
builder.Services.AddScoped<IMongoRepository<AdminLoginHistory>>(sp =>
    new MongoRepository<AdminLoginHistory>(sp.GetRequiredService<IMongoDatabase>(), "AdminLoginHistory"));
builder.Services.AddScoped<IAdminSecurityService, AdminSecurityService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.Configure<SteamSettings>(builder.Configuration.GetSection("SteamSettings"));
builder.Services.AddHttpClient<ISteamAuthService, SteamAuthService>();
builder.Services.Configure<GoogleSettings>(builder.Configuration.GetSection("GoogleSettings"));
builder.Services.AddScoped<IGoogleAuthService, GoogleAuthService>();
builder.Services.AddScoped<IBalanceAnalyticsService, BalanceAnalyticsService>();
builder.Services.AddScoped<IBalanceDraftService, BalanceDraftService>();
builder.Services.AddScoped<IMaintenanceWorkflowService, MaintenanceWorkflowService>();
builder.Services.AddHostedService<MaintenanceSchedulerService>();
builder.Services.AddScoped<IGameVersionService, GameVersionService>();
builder.Services.AddScoped<ISystemConfigService, SystemConfigService>();
builder.Services.AddScoped<IMongoRepository<GameEventConfig>>(sp =>
    new MongoRepository<GameEventConfig>(sp.GetRequiredService<IMongoDatabase>(), "GameEventConfigs"));
builder.Services.AddScoped<IMongoRepository<PlayerEventProgress>>(sp =>
    new MongoRepository<PlayerEventProgress>(sp.GetRequiredService<IMongoDatabase>(), "PlayerEventProgress"));
builder.Services.AddScoped<IGameEventService, GameEventService>();
builder.Services.AddScoped<IUserSessionService, UserSessionService>();

var jwtSettings = builder.Configuration.GetSection("JwtSettings").Get<JwtSettings>()!;
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidAudience = jwtSettings.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SecretKey))
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var principal = context.Principal;
                var playerId = principal?.FindFirst("PlayerId")?.Value
                    ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                var versionClaim = principal?.FindFirst("tv")?.Value;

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
            },
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddSignalR();

builder.Services.AddAuthorization();
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", builder =>
    {
        builder.AllowAnyOrigin()
               .AllowAnyMethod()
               .AllowAnyHeader();
    });
});

builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter JWT Bearer token"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.UseCors("AllowAll");

// Track HTTP API latency, 4xx/5xx error rates, and persist unhandled 5xx system diagnostics
app.Use(async (context, next) =>
{
    var tracker = context.RequestServices.GetRequiredService<ApiTelemetryTracker>();
    var diagnostics = context.RequestServices.GetRequiredService<ITechnicalDiagnosticsService>();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        await next();
        sw.Stop();
        var status = context.Response.StatusCode;
        var path = context.Request.Path.Value;
        tracker.Record(context.Request.Method, path, status, sw.Elapsed.TotalMilliseconds);

        if (status >= 500 && !ApiTelemetryTracker.ShouldIgnorePath(path))
        {
            await diagnostics.LogAsync(
                category: "SYSTEM_ERROR",
                severity: "ERROR",
                source: "HttpPipeline",
                message: $"HTTP {status} returned for {context.Request.Method} {path}",
                requestPath: path,
                statusCode: status,
                ipAddress: context.Connection.RemoteIpAddress?.ToString(),
                details: $"Latency={Math.Round(sw.Elapsed.TotalMilliseconds, 1)}ms");
        }
    }
    catch (Exception ex)
    {
        sw.Stop();
        var path = context.Request.Path.Value;
        tracker.Record(context.Request.Method, path, 500, sw.Elapsed.TotalMilliseconds);
        if (!ApiTelemetryTracker.ShouldIgnorePath(path))
        {
            await diagnostics.LogAsync(
                category: "SYSTEM_ERROR",
                severity: "CRITICAL",
                source: "UnhandledExceptionMiddleware",
                message: $"Unhandled exception on {context.Request.Method} {path}: {ex.Message}",
                requestPath: path,
                statusCode: 500,
                ipAddress: context.Connection.RemoteIpAddress?.ToString(),
                details: ex.ToString());
        }
        throw;
    }
});

app.UseAuthentication();
app.UseAuthorization();

// Backward-compatible client version gate: only enforces 426 Upgrade Required when a Player client
// explicitly sends the X-Client-Version header and it is older than MinSupportedVersion.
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
                AdminSecurityHelper.NormalizeRoleName(context.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "Player"),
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

app.MapControllers();
app.MapHub<SupportHub>("/hubs/support");
app.MapHub<LobbyHub>("/hubs/lobby");

using (var scope = app.Services.CreateScope())
{
    var database = scope.ServiceProvider.GetRequiredService<IMongoDatabase>();
    await SeedData.InitializeAsync(database);

    // Sync in-memory ServerState gates from persisted SystemConfig.MaintenanceMode so maintenance survives restarts
    try
    {
        var sysConfigSvc = scope.ServiceProvider.GetRequiredService<ISystemConfigService>();
        var sysCfg = await sysConfigSvc.GetConfigAsync();
        if (sysCfg != null && sysCfg.MaintenanceMode)
        {
            var serverState = scope.ServiceProvider.GetRequiredService<ServerState>();
            serverState.LoginBlocked = true;
            serverState.MatchmakingBlocked = true;
            Console.WriteLine("[Startup] Restored MaintenanceMode gates (LoginBlocked=true, MatchmakingBlocked=true) from SystemConfig.");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Startup] Warning: Failed to sync MaintenanceMode gates: {ex.Message}");
    }

    // On first startup with empty BalanceVersionSnapshots, auto-backfill closed official release windows (0.901 -> 0.911)
    try
    {
        var snapCol = database.GetCollection<BalanceVersionSnapshot>("BalanceVersionSnapshots");
        if (await snapCol.CountDocumentsAsync(_ => true) == 0)
        {
            var analyticsSvc = scope.ServiceProvider.GetRequiredService<IBalanceAnalyticsService>();
            var created = await analyticsSvc.BackfillOfficialVersionSnapshotsAsync("Seed");
            Console.WriteLine($"[Seed] Backfilled {created.Count} official version balance snapshots.");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Seed] Warning: Failed to backfill balance snapshots: {ex.Message}");
    }
}


Console.WriteLine("=== FULL GAME SERVER IS RUNNING ===");
Console.WriteLine("REST API     → http://localhost:5276/swagger");


app.Run();

static int CompareVersionStrings(string left, string right)
{
    var lParts = left.TrimStart('v', 'V').Split('.');
    var rParts = right.TrimStart('v', 'V').Split('.');
    int maxLen = Math.Max(lParts.Length, rParts.Length);
    for (int i = 0; i < maxLen; i++)
    {
        int lVal = i < lParts.Length && int.TryParse(lParts[i], out var lv) ? lv : 0;
        int rVal = i < rParts.Length && int.TryParse(rParts[i], out var rv) ? rv : 0;
        if (lVal != rVal) return lVal.CompareTo(rVal);
    }
    return 0;
}
