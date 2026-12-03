using System.Linq.Expressions;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

/// <summary>
/// FN09 — AuthService.LoginWithContextAsync Unit Tests (UTCID01..UTCID05)
/// </summary>
public class AuthServiceTests
{
    private readonly Mock<IMongoRepository<User>> _userRepo = new();
    private readonly Mock<IMongoRepository<PlayerProfile>> _profileRepo = new();
    private readonly Mock<IMongoRepository<AdminRoleDefinition>> _roleRepo = new();
    private readonly Mock<IMongoRepository<AdminAuditLog>> _auditRepo = new();
    private readonly Mock<IMongoRepository<AdminLoginHistory>> _loginHistoryRepo = new();
    private readonly ServerState _serverState = new();
    private readonly AuthService _authSut;

    public AuthServiceTests()
    {
        var jwt = Options.Create(new JwtSettings
        {
            SecretKey = "SuperSecretUnitTestKey_AtLeast32CharsLong!!",
            Issuer = "PactkeeperTestIssuer",
            Audience = "PactkeeperTestAudience",
            ExpiryInMinutes = 60
        });

        _authSut = new AuthService(
            _userRepo.Object,
            _profileRepo.Object,
            _roleRepo.Object,
            _auditRepo.Object,
            _loginHistoryRepo.Object,
            jwt,
            _serverState);
    }

    [Fact]
    [Trait("Function", "FN09")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public async Task UTCID01_LoginWithContextAsync_ValidActiveAdmin_ReturnsJwtAndPermissions()
    {
        var hash = AdminSecurityHelper.HashPassword("AdminPass123!");
        var admin = new User
        {
            Id = "507f1f77bcf86cd799439011",
            Username = "admin",
            Role = "Admin",
            HasPassword = true,
            PasswordHash = hash,
            AccountStatus = "ACTIVE",
            IsBanned = false
        };
        _userRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<User, bool>>>())).ReturnsAsync(admin);
        _roleRepo.Setup(r => r.GetAllAsync()).ReturnsAsync(AdminSecurityHelper.GetDefaultRoleDefinitions().ToList());

        var (res, status, err) = await _authSut.LoginWithContextAsync(new LoginDto("admin", "AdminPass123!"), "127.0.0.1", "xUnit");

        Assert.Equal(200, status);
        Assert.Null(err);
        Assert.NotNull(res);
        Assert.False(string.IsNullOrEmpty(res!.Token));
        Assert.NotNull(res.Permissions);
        Assert.Contains("security.accounts", res.Permissions!);
    }

    [Fact]
    [Trait("Function", "FN09")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "A")]
    public async Task UTCID02_LoginWithContextAsync_EmptyCredentials_Returns401()
    {
        var (res, status, err) = await _authSut.LoginWithContextAsync(new LoginDto("", ""), "127.0.0.1", "xUnit");

        Assert.Null(res);
        Assert.Equal(401, status);
        Assert.Contains("required", err);
    }

    [Fact]
    [Trait("Function", "FN09")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "A")]
    public async Task UTCID03_LoginWithContextAsync_WrongPassword_Returns401AndLogsHistory()
    {
        var admin = new User
        {
            Id = "507f1f77bcf86cd799439011",
            Username = "admin",
            Role = "Admin",
            HasPassword = true,
            PasswordHash = AdminSecurityHelper.HashPassword("CorrectPass!")
        };
        _userRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<User, bool>>>())).ReturnsAsync(admin);

        var (res, status, err) = await _authSut.LoginWithContextAsync(new LoginDto("admin", "WrongPass!"), "127.0.0.1", "xUnit");

        Assert.Null(res);
        Assert.Equal(401, status);
        _loginHistoryRepo.Verify(h => h.CreateAsync(It.Is<AdminLoginHistory>(l => l.Status == "FAILED")), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN09")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "A")]
    public async Task UTCID04_LoginWithContextAsync_BannedStaff_Returns403Suspended()
    {
        var hash = AdminSecurityHelper.HashPassword("ModPass!");
        var bannedMod = new User
        {
            Id = "507f1f77bcf86cd799439012",
            Username = "mod_banned",
            Role = "Moderator",
            HasPassword = true,
            PasswordHash = hash,
            IsBanned = true,
            AccountStatus = "ACTIVE"
        };
        _userRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<User, bool>>>())).ReturnsAsync(bannedMod);

        var (res, status, err) = await _authSut.LoginWithContextAsync(new LoginDto("mod_banned", "ModPass!"), "127.0.0.1", "xUnit");

        Assert.Null(res);
        Assert.Equal(403, status);
        Assert.Contains("suspended", err);
    }

    [Fact]
    [Trait("Function", "FN09")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "A")]
    public async Task UTCID05_LoginWithContextAsync_LockedStaffAccount_Returns403AndAudits()
    {
        var hash = AdminSecurityHelper.HashPassword("TechPass!");
        var lockedTech = new User
        {
            Id = "507f1f77bcf86cd799439013",
            Username = "tech_locked",
            Role = "Technical Support",
            HasPassword = true,
            PasswordHash = hash,
            IsBanned = false,
            AccountStatus = "LOCKED"
        };
        _userRepo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<User, bool>>>())).ReturnsAsync(lockedTech);
        _auditRepo.Setup(a => a.GetAllByFilterAsync(It.IsAny<Expression<Func<AdminAuditLog, bool>>>())).ReturnsAsync([]);

        var (res, status, err) = await _authSut.LoginWithContextAsync(new LoginDto("tech_locked", "TechPass!"), "127.0.0.1", "xUnit");

        Assert.Null(res);
        Assert.Equal(403, status);
        Assert.Contains("LOCKED", err);
        _auditRepo.Verify(a => a.CreateAsync(It.Is<AdminAuditLog>(l => l.Action == "RESTRICTED_ACCOUNT_LOGIN_BLOCKED")), Times.Once);
    }
}
