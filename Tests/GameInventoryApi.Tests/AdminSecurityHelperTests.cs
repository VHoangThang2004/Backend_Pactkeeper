using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Xunit;

namespace GameInventoryApi.Tests;

/// <summary>
/// FN08 — AdminSecurityHelper Unit Tests (UTCID01..UTCID10)
/// </summary>
public class AdminSecurityHelperTests
{
    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public void UTCID01_HashAndVerifyPassword_ValidPassword_ReturnsTrue()
    {
        var hash = AdminSecurityHelper.HashPassword("Pactkeeper@2026");
        Assert.StartsWith("pbkdf2$100000$", hash);
        Assert.True(AdminSecurityHelper.IsHashedPassword(hash));
        Assert.True(AdminSecurityHelper.VerifyPassword("Pactkeeper@2026", hash));
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "A")]
    public void UTCID02_VerifyPassword_WrongPassword_ReturnsFalse()
    {
        var hash = AdminSecurityHelper.HashPassword("CorrectPass!");
        Assert.False(AdminSecurityHelper.VerifyPassword("WrongPass!", hash));
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "A")]
    public void UTCID03_VerifyPassword_MalformedOrEmpty_ReturnsFalse()
    {
        Assert.False(AdminSecurityHelper.VerifyPassword("", "pbkdf2$100000$abc$def"));
        Assert.False(AdminSecurityHelper.VerifyPassword("pass", null));
        Assert.False(AdminSecurityHelper.VerifyPassword("pass", "pbkdf2$100000$not-base64!$***"));
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "B")]
    public void UTCID04_VerifyPassword_LegacyPlaintext_MatchesExactString()
    {
        Assert.False(AdminSecurityHelper.IsHashedPassword("admin123"));
        Assert.False(AdminSecurityHelper.IsHashedPassword("pbkdf2$100000$not-base64!$***"));
        Assert.True(AdminSecurityHelper.VerifyPassword("admin123", "admin123"));
        Assert.False(AdminSecurityHelper.VerifyPassword("Admin123", "admin123"));
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "N")]
    public void UTCID05_NormalizeRoleName_Aliases_MapsToCanonicalNames()
    {
        Assert.Equal("Admin", AdminSecurityHelper.NormalizeRoleName(" admin "));
        Assert.Equal("Moderator", AdminSecurityHelper.NormalizeRoleName("mod"));
        Assert.Equal("Technical Support", AdminSecurityHelper.NormalizeRoleName("cskh"));
        Assert.Equal("Technical Support", AdminSecurityHelper.NormalizeRoleName("techsupport"));
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "A")]
    public void UTCID06_NormalizeAccountStatus_InvalidStatus_DefaultsToActive()
    {
        Assert.Equal("LOCKED", AdminSecurityHelper.NormalizeAccountStatus("locked"));
        Assert.Equal("DISABLED", AdminSecurityHelper.NormalizeAccountStatus("DISABLED"));
        Assert.Equal("ACTIVE", AdminSecurityHelper.NormalizeAccountStatus("unknown_state"));
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "N")]
    public void UTCID07_SanitizePermissions_MixedInput_DeduplicatesAndFiltersInvalid()
    {
        var sanitized = AdminSecurityHelper.SanitizePermissions(["PLAYERS.VIEW", "players.view", "hack.root", "  ", "matches.view"]);
        Assert.Equal(["players.view", "matches.view"], sanitized);
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID08")]
    [Trait("Type", "A")]
    public void UTCID08_EnforceRolePermissionBoundaries_ModeratorWithSecurityPerms_StripsAdminExclusive()
    {
        var perms = AdminSecurityHelper.EnforceRolePermissionBoundaries("Moderator", ["players.view", "security.accounts", "security.roles", "security.audit"]);
        Assert.Equal(["players.view"], perms);
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID09")]
    [Trait("Type", "B")]
    public void UTCID09_EnforceRolePermissionBoundaries_AdminMissingCritical_RestoresCriticalPermissions()
    {
        var perms = AdminSecurityHelper.EnforceRolePermissionBoundaries("Admin", ["dashboard.view"]);
        Assert.Contains("security.accounts", perms);
        Assert.Contains("security.roles", perms);
        Assert.Contains("security.audit", perms);
        Assert.Contains("dashboard.view", perms);
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID10")]
    [Trait("Type", "N")]
    public void UTCID10_ResolveEffectivePermissions_PlayerAndModeratorCustomOverrides_EnforcesBoundaries()
    {
        var roles = AdminSecurityHelper.GetDefaultRoleDefinitions();

        var playerPerms = AdminSecurityHelper.ResolveEffectivePermissions(new User { Role = "Player", CustomPermissions = ["players.ban"] }, roles);
        Assert.Empty(playerPerms);

        var modPerms = AdminSecurityHelper.ResolveEffectivePermissions(new User { Role = "Moderator", CustomPermissions = ["shops.manage", "security.roles"] }, roles);
        Assert.Contains("players.ban", modPerms);
        Assert.Contains("shops.manage", modPerms);
        Assert.DoesNotContain("security.roles", modPerms);
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID11")]
    [Trait("Type", "N")]
    public void UTCID11_EventsPermissions_SanitizedAndScopedToAdminDefault()
    {
        Assert.Contains("events.view", AdminSecurityHelper.AllPermissions);
        Assert.Contains("events.manage", AdminSecurityHelper.AllPermissions);

        var sanitized = AdminSecurityHelper.SanitizePermissions(["EVENTS.VIEW", "events.manage", "invalid.perm"]);
        Assert.Equal(["events.view", "events.manage"], sanitized);

        var roles = AdminSecurityHelper.GetDefaultRoleDefinitions();
        var adminRole = roles.First(r => r.Name == "Admin");
        var modRole = roles.First(r => r.Name == "Moderator");
        var techRole = roles.First(r => r.Name == "Technical Support");

        Assert.Contains("events.view", adminRole.Permissions);
        Assert.Contains("events.manage", adminRole.Permissions);
        Assert.DoesNotContain("events.view", modRole.Permissions);
        Assert.DoesNotContain("events.manage", modRole.Permissions);
        Assert.DoesNotContain("events.view", techRole.Permissions);
        Assert.DoesNotContain("events.manage", techRole.Permissions);
    }

    [Fact]
    [Trait("Function", "FN08")]
    [Trait("UTCID", "UTCID12")]
    [Trait("Type", "N")]
    public void UTCID12_DeprecatedPaymentsTroubleshoot_RemovedFromCatalogAndSanitizedOut()
    {
        Assert.DoesNotContain("payments.troubleshoot", AdminSecurityHelper.AllPermissions);

        var sanitized = AdminSecurityHelper.SanitizePermissions(["payments.view", "payments.troubleshoot", "payments.manage"]);
        Assert.Equal(["payments.view", "payments.manage"], sanitized);

        foreach (var role in AdminSecurityHelper.GetDefaultRoleDefinitions())
        {
            Assert.DoesNotContain("payments.troubleshoot", role.Permissions);
        }
    }
}
