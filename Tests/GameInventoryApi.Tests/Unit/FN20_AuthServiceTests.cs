using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Microsoft.Extensions.Options;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-20: AuthService (F-10; BR-01, BR-19, BR-27)
/// Tests staff/player login context, banned/suspended account blocking, and password change rules.
/// </summary>
public class FN20_AuthServiceTests
{
    private static (AuthService Service, InMemoryMongoRepository<User> Users, InMemoryMongoRepository<AdminLoginHistory> LoginHistory, InMemoryMongoRepository<AdminAuditLog> AuditLogs)
        CreateSut()
    {
        var users = new InMemoryMongoRepository<User>();
        var profiles = new InMemoryMongoRepository<PlayerProfile>();
        var roles = new InMemoryMongoRepository<AdminRoleDefinition>(AdminSecurityHelper.GetDefaultRoleDefinitions());
        var audits = new InMemoryMongoRepository<AdminAuditLog>();
        var history = new InMemoryMongoRepository<AdminLoginHistory>();
        var jwt = Options.Create(new JwtSettings
        {
            SecretKey = BackendTestServerFactory.TestJwtSecret,
            Issuer = BackendTestServerFactory.TestJwtIssuer,
            Audience = BackendTestServerFactory.TestJwtAudience,
            ExpiryInMinutes = 60
        });

        var sessions = new UserSessionService(users);
        var svc = new AuthService(users, profiles, roles, audits, history, sessions, jwt, new ServerState());
        return (svc, users, history, audits);
    }

    [Fact] // UTCID01 [N]
    public async Task UTCID01_LoginWithContext_ValidAdminCredentials_Returns200JwtAndLogsHistory()
    {
        var (svc, users, history, _) = CreateSut();
        await users.CreateAsync(new User
        {
            Username = "admin_qa",
            Role = "Admin",
            AccountStatus = "ACTIVE",
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword("AdminPass@1")
        });

        var (resp, status, err) = await svc.LoginWithContextAsync(
            new LoginDto("admin_qa", "AdminPass@1", "Admin"), "127.0.0.1", "xUnit");

        Assert.Equal(200, status);
        Assert.Null(err);
        Assert.NotNull(resp);
        Assert.False(string.IsNullOrWhiteSpace(resp!.Token));
        Assert.Equal("Admin", resp.Role);
        var logs = await history.GetAllAsync();
        Assert.Single(logs);
        Assert.Equal("SUCCESS", logs[0].Status);
    }

    [Fact] // UTCID02 [A]
    public async Task UTCID02_LoginWithContext_EmptyUsernameOrPassword_Returns401()
    {
        var (svc, _, _, _) = CreateSut();

        var (resp, status, err) = await svc.LoginWithContextAsync(
            new LoginDto("", ""), "127.0.0.1", "xUnit");

        Assert.Equal(401, status);
        Assert.Null(resp);
        Assert.Contains("required", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID03 [A]
    public async Task UTCID03_LoginWithContext_WrongPassword_Returns401AndLogsFailedHistory()
    {
        var (svc, users, history, _) = CreateSut();
        await users.CreateAsync(new User
        {
            Username = "mod_qa",
            Role = "Moderator",
            AccountStatus = "ACTIVE",
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword("CorrectPass@1")
        });

        var (resp, status, _) = await svc.LoginWithContextAsync(
            new LoginDto("mod_qa", "WrongPass@1"), "127.0.0.1", "xUnit");

        Assert.Equal(401, status);
        Assert.Null(resp);
        var logs = await history.GetAllAsync();
        Assert.Single(logs);
        Assert.Equal("FAILED", logs[0].Status);
    }

    [Fact] // UTCID04 [B]
    public async Task UTCID04_LoginWithContext_BannedStaffAccount_Returns403Suspended()
    {
        var (svc, users, _, _) = CreateSut();
        await users.CreateAsync(new User
        {
            Username = "banned_mod",
            Role = "Moderator",
            AccountStatus = "ACTIVE",
            IsBanned = true,
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword("ModPass@123")
        });

        var (_, status, err) = await svc.LoginWithContextAsync(
            new LoginDto("banned_mod", "ModPass@123"), "127.0.0.1", "xUnit");

        Assert.Equal(403, status);
        Assert.Contains("suspended", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID05 [B]
    public async Task UTCID05_LoginWithContext_LockedAccountStatus_Returns403AndWritesAudit()
    {
        var (svc, users, _, audits) = CreateSut();
        await users.CreateAsync(new User
        {
            Username = "locked_mod",
            Role = "Moderator",
            AccountStatus = "LOCKED",
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword("ModPass@123")
        });

        var (_, status, err) = await svc.LoginWithContextAsync(
            new LoginDto("locked_mod", "ModPass@123"), "127.0.0.1", "xUnit");

        Assert.Equal(403, status);
        Assert.Contains("LOCKED", err!);
        Assert.Single(await audits.GetAllAsync());
    }

    [Fact] // UTCID06 [B]
    public async Task UTCID06_ChangePassword_NewPasswordLength7_Returns400MinimumLength()
    {
        var (svc, _, _, _) = CreateSut();
        var validId = ObjectId.GenerateNewId().ToString();

        var (ok, status, msg) = await svc.ChangePasswordAsync(validId, "OldPass@1", "1234567");

        Assert.False(ok);
        Assert.Equal(400, status);
        Assert.Contains("8 characters", msg);
    }

    [Fact] // UTCID07 [A]
    public async Task UTCID07_ChangePassword_SameAsCurrentPassword_Returns400()
    {
        var (svc, _, _, _) = CreateSut();
        var validId = ObjectId.GenerateNewId().ToString();

        var (ok, status, msg) = await svc.ChangePasswordAsync(validId, "SamePass@1", "SamePass@1");

        Assert.False(ok);
        Assert.Equal(400, status);
        Assert.Contains("differ", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID08 [N]
    public async Task UTCID08_ChangePassword_Valid8CharNewPassword_UpdatesHashAndReturns200()
    {
        var (svc, users, _, _) = CreateSut();
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Username = "tech_qa",
            Role = "Technical Support",
            AccountStatus = "ACTIVE",
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword("OldPass@1")
        };
        await users.CreateAsync(user);

        var (ok, status, _) = await svc.ChangePasswordAsync(user.Id, "OldPass@1", "NewPass@2");

        Assert.True(ok);
        Assert.Equal(200, status);
        var updated = await users.GetByIdAsync(user.Id);
        Assert.True(AdminSecurityHelper.VerifyPassword("NewPass@2", updated!.PasswordHash));
    }
}
