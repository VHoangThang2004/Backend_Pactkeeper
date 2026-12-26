using System.IdentityModel.Tokens.Jwt;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Moq;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-32: GoogleAuthService, UserSessionService &amp; GameNotificationService (F-10, F-17; BR-01, BR-24, UC-01)
/// Tests real Player Google Auth login/maintenance blocking, Single Active Session token versioning,
/// and Maintenance Mailbox Gem reward merge &amp; idempotent claim logic.
/// </summary>
public class FN32_GoogleAuthSessionAndMailboxTests
{
    private static (GoogleAuthService GoogleAuth, UserSessionService Sessions, InMemoryMongoRepository<User> Users, InMemoryMongoRepository<PlayerProfile> Profiles, ServerState ServerState, Mock<IPlayerProfileService> ProfileSvcMock)
        CreateGoogleSut()
    {
        var users = new InMemoryMongoRepository<User>();
        var profiles = new InMemoryMongoRepository<PlayerProfile>();
        var serverState = new ServerState();
        var sessions = new UserSessionService(users);
        var profileSvcMock = new Mock<IPlayerProfileService>();
        profileSvcMock.Setup(p => p.CreateInitialProfileAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string pid, string uname) =>
            {
                var prof = new PlayerProfile { Id = ObjectId.GenerateNewId().ToString(), PlayerId = pid, Username = uname };
                return profiles.CreateAsync(prof);
            });
        profileSvcMock.Setup(p => p.GetByFilterAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>>()))
            .Returns((System.Linq.Expressions.Expression<Func<PlayerProfile, bool>> expr) => profiles.GetByFilterAsync(expr));
        profileSvcMock.Setup(p => p.UpdateAsync(It.IsAny<string>(), It.IsAny<PlayerProfile>()))
            .Returns((string id, PlayerProfile p) => profiles.UpdateAsync(id, p));

        var jwt = Options.Create(new JwtSettings
        {
            SecretKey = BackendTestServerFactory.TestJwtSecret,
            Issuer = BackendTestServerFactory.TestJwtIssuer,
            Audience = BackendTestServerFactory.TestJwtAudience,
            ExpiryInMinutes = 60
        });
        var googleOpts = Options.Create(new GoogleSettings { ClientId = "test-client-id" });
        var svc = new GoogleAuthService(users, profileSvcMock.Object, jwt, googleOpts, serverState, sessions);
        return (svc, sessions, users, profiles, serverState, profileSvcMock);
    }

    [Fact] // UTCID01 [N] -> TC-234
    public async Task UTCID01_GoogleLogin_FirstTimePlayer_CreatesUserProfileAndIssuesJwtWithTv1()
    {
        var (svc, _, users, profiles, _, profileSvcMock) = CreateGoogleSut();

        var res = await svc.LoginWithGoogleAsync(new GoogleLoginDto("mock_google_user_01"));

        Assert.NotNull(res);
        Assert.Equal("Player", res!.Role);
        Assert.Single(await users.GetAllAsync());
        Assert.Single(await profiles.GetAllAsync());
        profileSvcMock.Verify(p => p.CreateInitialProfileAsync(res.PlayerId, res.Username), Times.Once());

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(res.Token);
        Assert.Equal("1", jwt.Claims.Single(c => c.Type == "tv").Value);
    }

    [Fact] // UTCID02 [N]
    public async Task UTCID02_GoogleLogin_ReturningPlayer_ReusesUserAndIncrementsTokenVersionTo2()
    {
        var (svc, _, users, _, _, profileSvcMock) = CreateGoogleSut();

        var first = await svc.LoginWithGoogleAsync(new GoogleLoginDto("mock_return_02"));
        var second = await svc.LoginWithGoogleAsync(new GoogleLoginDto("mock_return_02"));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first!.PlayerId, second!.PlayerId);
        Assert.Single(await users.GetAllAsync());
        profileSvcMock.Verify(p => p.CreateInitialProfileAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once());

        var tv2 = new JwtSecurityTokenHandler().ReadJwtToken(second.Token).Claims.Single(c => c.Type == "tv").Value;
        Assert.Equal("2", tv2);
    }

    [Fact] // UTCID03 [B]
    public async Task UTCID03_GoogleLogin_WhenMaintenanceLoginBlocked_ReturnsNull()
    {
        var (svc, _, users, _, serverState, _) = CreateGoogleSut();
        serverState.LoginBlocked = true;

        var res = await svc.LoginWithGoogleAsync(new GoogleLoginDto("mock_blocked_03"));

        Assert.Null(res);
        Assert.Empty(await users.GetAllAsync());
    }

    [Fact] // UTCID04 [A]
    public async Task UTCID04_GoogleLogin_MalformedIdToken_ReturnsNullSafely()
    {
        var (svc, _, _, _, _, _) = CreateGoogleSut();

        var res = await svc.LoginWithGoogleAsync(new GoogleLoginDto("not.a.valid.google.jwt"));

        Assert.Null(res);
    }

    [Fact] // UTCID05 [A]
    public async Task UTCID05_IsCurrentSession_StaleTokenVersionOrInvalidObjectId_ReturnsFalse()
    {
        var users = new InMemoryMongoRepository<User>();
        var user = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "sess_p1", Role = "Player", TokenVersion = 3 };
        await users.CreateAsync(user);
        var svc = new UserSessionService(users);

        Assert.True(await svc.IsCurrentSessionAsync(user.Id, 3));
        Assert.False(await svc.IsCurrentSessionAsync(user.Id, 2));
        Assert.False(await svc.IsCurrentSessionAsync("not-an-objectid", 3));
    }

    [Fact] // UTCID06 [B] -> TC-235
    public async Task UTCID06_RevokeSession_DelayedLogoutFromOlderDevice_DoesNotRevokeNewerSession()
    {
        var users = new InMemoryMongoRepository<User>();
        var user = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "sess_p2", Role = "Player", TokenVersion = 2 };
        await users.CreateAsync(user);
        var svc = new UserSessionService(users);

        // Device A (tv=1) sends delayed logout after Device B (tv=2) already logged in
        bool staleRevoked = await svc.RevokeSessionAsync(user.Id, 1);
        Assert.False(staleRevoked);
        Assert.True(await svc.IsCurrentSessionAsync(user.Id, 2));

        // Device B (tv=2) logs out cleanly -> increments tv to 3
        bool currentRevoked = await svc.RevokeSessionAsync(user.Id, 2);
        Assert.True(currentRevoked);
        Assert.False(await svc.IsCurrentSessionAsync(user.Id, 2));
    }

    [Fact] // UTCID07 [B]
    public async Task UTCID07_RevokeAllPlayerSessions_RevokesOnlyPlayersAndPreservesStaff()
    {
        var users = new InMemoryMongoRepository<User>();
        var p1 = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "g_player1", Role = "Player", TokenVersion = 1 };
        var admin = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "staff_admin", Role = "Admin", TokenVersion = 1 };
        var tech = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "staff_tech", Role = "Technical Support", TokenVersion = 1 };
        await users.CreateAsync(p1);
        await users.CreateAsync(admin);
        await users.CreateAsync(tech);
        var svc = new UserSessionService(users);

        int count = await svc.RevokeAllPlayerSessionsAsync();

        Assert.Equal(1, count);
        Assert.False(await svc.IsCurrentSessionAsync(p1.Id, 1));
        Assert.True(await svc.IsCurrentSessionAsync(admin.Id, 1));
        Assert.True(await svc.IsCurrentSessionAsync(tech.Id, 1));
    }

    [Fact] // UTCID08 [N]
    public async Task UTCID08_GameNotification_CreateMaintenanceReward_MergesWithoutDuplication()
    {
        var notifs = new InMemoryMongoRepository<GameNotification>();
        var profiles = new InMemoryMongoRepository<PlayerProfile>([new PlayerProfile { PlayerId = "p1", Username = "g_p1", Gems = 100 }]);
        var svc = new GameNotificationService(notifs, profiles);

        await svc.UpsertMaintenanceNotificationAsync("p1", "cycle-1", "Maintenance", "Maintenance Notice", "Patch v0.913 soon");
        var merged = await svc.UpsertMaintenanceNotificationAsync("p1", "cycle-1", "Maintenance", "Maintenance Complete", "Compensation 250 Gems", rewardGems: 250);

        Assert.Equal(250, merged.RewardGems);
        Assert.False(merged.IsClaimed);
        Assert.Single(await svc.GetPlayerGameNotificationsAsync("p1"));
    }

    [Fact] // UTCID09 [B] -> TC-239
    public async Task UTCID09_GameNotification_MarkAsReadDoesNotCreditGems_ClaimCreditsOnceIdempotently()
    {
        var notifs = new InMemoryMongoRepository<GameNotification>();
        var profiles = new InMemoryMongoRepository<PlayerProfile>([new PlayerProfile { PlayerId = "p1", Username = "g_p1", Gems = 100 }]);
        var svc = new GameNotificationService(notifs, profiles);

        var mail = await svc.UpsertMaintenanceNotificationAsync("p1", "cycle-2", "Maintenance", "Maintenance Reward", "Enjoy 300 Gems", rewardGems: 300);

        // Reading mail must NOT auto-credit Gems
        Assert.True(await svc.MarkAsReadAsync("p1", mail.Id));
        Assert.Equal(100, (await profiles.GetByFilterAsync(p => p.PlayerId == "p1"))!.Gems);

        // First claim credits +300 Gems
        var firstClaim = await svc.ClaimMaintenanceRewardAsync("p1", mail.Id);
        Assert.True(firstClaim.Success);
        Assert.False(firstClaim.AlreadyClaimed);
        Assert.Equal(400, firstClaim.GemsBalance);

        // Second claim is idempotent (AlreadyClaimed = true, balance unchanged)
        var secondClaim = await svc.ClaimMaintenanceRewardAsync("p1", mail.Id);
        Assert.True(secondClaim.Success);
        Assert.True(secondClaim.AlreadyClaimed);
        Assert.Equal(400, secondClaim.GemsBalance);
    }

    [Fact] // UTCID10 [A]
    public async Task UTCID10_GameNotification_ClaimUnknownOrOtherPlayersMail_ReturnsFailure()
    {
        var notifs = new InMemoryMongoRepository<GameNotification>();
        var profiles = new InMemoryMongoRepository<PlayerProfile>([
            new PlayerProfile { PlayerId = "p1", Username = "g_p1", Gems = 100 },
            new PlayerProfile { PlayerId = "p2", Username = "g_p2", Gems = 100 }
        ]);
        var svc = new GameNotificationService(notifs, profiles);

        var p1Mail = await svc.UpsertMaintenanceNotificationAsync("p1", "cycle-3", "Maintenance", "Maintenance Reward", "Only for p1", rewardGems: 200);

        var otherClaim = await svc.ClaimMaintenanceRewardAsync("p2", p1Mail.Id);
        var unknownClaim = await svc.ClaimMaintenanceRewardAsync("p1", ObjectId.GenerateNewId().ToString());

        Assert.False(otherClaim.Success);
        Assert.False(unknownClaim.Success);
        Assert.Equal(100, (await profiles.GetByFilterAsync(p => p.PlayerId == "p2"))!.Gems);
    }
}
