using GameInventoryApi.Models;
using GameInventoryApi.Services;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-19: AdminSecurityHelper (F-10; BR-01, BR-02, BR-27)
/// Tests password hashing/verification (PBKDF2-SHA256) and RBAC permission sanitization/boundaries.
/// </summary>
public class FN19_AdminSecurityHelperTests
{
    [Fact] // UTCID01 [N] -> TC-136
    public void UTCID01_HashAndVerifyPassword_ValidPasscode_ReturnsTrueAndRecognizesHash()
    {
        var hash = AdminSecurityHelper.HashPassword("StrongPass@2026");

        Assert.True(AdminSecurityHelper.IsHashedPassword(hash));
        Assert.True(AdminSecurityHelper.VerifyPassword("StrongPass@2026", hash));
    }

    [Fact] // UTCID02 [A] -> TC-138
    public void UTCID02_VerifyPassword_WrongPasscode_ReturnsFalse()
    {
        var hash = AdminSecurityHelper.HashPassword("StrongPass@2026");

        Assert.False(AdminSecurityHelper.VerifyPassword("WrongPass@2026", hash));
    }

    [Fact] // UTCID03 [A]
    public void UTCID03_VerifyPassword_EmptyOrNullInput_ReturnsFalse()
    {
        var hash = AdminSecurityHelper.HashPassword("StrongPass@2026");

        Assert.False(AdminSecurityHelper.VerifyPassword(string.Empty, hash));
        Assert.False(AdminSecurityHelper.VerifyPassword("StrongPass@2026", null));
    }

    [Fact] // UTCID04 [B]
    public void UTCID04_VerifyPassword_MalformedHashFormat_ReturnsFalse()
    {
        Assert.False(AdminSecurityHelper.IsHashedPassword("PBKDF2$notanumber$abc$def"));
        Assert.False(AdminSecurityHelper.VerifyPassword("anything", "PBKDF2$0$abc$def"));
    }

    [Fact] // UTCID05 [N]
    public void UTCID05_NormalizeRoleName_AliasesResolveToCanonicalRoleNames()
    {
        Assert.Equal("Admin", AdminSecurityHelper.NormalizeRoleName(" admin "));
        Assert.Equal("Moderator", AdminSecurityHelper.NormalizeRoleName("mod"));
        Assert.Equal("Technical Support", AdminSecurityHelper.NormalizeRoleName("cskh"));
        Assert.Equal("Player", AdminSecurityHelper.NormalizeRoleName("PLAYER"));
    }

    [Fact] // UTCID06 [A]
    public void UTCID06_SanitizePermissions_StripsUnknownDuplicatesAndWhitespace()
    {
        var result = AdminSecurityHelper.SanitizePermissions(
            ["PLAYERS.VIEW", "players.view", "invalid.root.access", "  ", "events.manage"]);

        Assert.Equal(["players.view", "events.manage"], result);
    }

    [Fact] // UTCID07 [B] -> TC-137
    public void UTCID07_EnforceRolePermissionBoundaries_ModeratorCannotReceiveAdminExclusivePermissions()
    {
        var enforced = AdminSecurityHelper.EnforceRolePermissionBoundaries(
            "Moderator",
            ["players.view", "security.accounts", "security.roles", "events.view"]);

        Assert.Contains("players.view", enforced);
        Assert.Contains("events.view", enforced);
        Assert.DoesNotContain("security.accounts", enforced);
        Assert.DoesNotContain("security.roles", enforced);
    }

    [Fact] // UTCID08 [B]
    public void UTCID08_EnforceRolePermissionBoundaries_AdminAlwaysRetainsCriticalPermissions()
    {
        var enforced = AdminSecurityHelper.EnforceRolePermissionBoundaries("Admin", ["players.view"]);

        Assert.Contains("security.accounts", enforced);
        Assert.Contains("security.roles", enforced);
        Assert.Contains("security.audit", enforced);
    }

    [Fact] // UTCID09 [N]
    public void UTCID09_ResolveEffectivePermissions_MergesRoleAndCustomPermissionsSafely()
    {
        var roles = AdminSecurityHelper.GetDefaultRoleDefinitions();
        var mod = new User
        {
            Username = "mod_test",
            Role = "Moderator",
            CustomPermissions = ["events.manage", "security.roles"]
        };

        var effective = AdminSecurityHelper.ResolveEffectivePermissions(mod, roles);

        Assert.Contains("events.manage", effective);
        Assert.DoesNotContain("security.roles", effective);
    }

    [Fact] // UTCID10 [B]
    public void UTCID10_ResolveEffectivePermissions_PlayerRoleAlwaysHasEmptyAdminPermissions()
    {
        var roles = AdminSecurityHelper.GetDefaultRoleDefinitions();
        var player = new User
        {
            Username = "player_test",
            Role = "Player",
            CustomPermissions = ["players.view", "security.accounts"]
        };

        var effective = AdminSecurityHelper.ResolveEffectivePermissions(player, roles);

        Assert.Empty(effective);
    }
}
