using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-30: AdminSecurityService (F-10; UC-09, BR-01, BR-02, BR-27)
/// Tests staff account governance for Admin, Moderator, and Technical Support roles:
/// creation, role assignment, status locking, deletion guards, audit logging, and effective permissions.
/// </summary>
public class FN30_AdminSecurityServiceTests
{
    private sealed class StubPermissionCache(
        InMemoryMongoRepository<User> users,
        InMemoryMongoRepository<AdminRoleDefinition> roles) : IRolePermissionCache
    {
        public int InvalidateCalls { get; private set; }
        public async Task<HashSet<string>> GetEffectivePermissionsAsync(string? userId, string? roleClaim)
        {
            var allRoles = await roles.GetAllAsync();
            var user = !string.IsNullOrWhiteSpace(userId) ? await users.GetByIdAsync(userId) : null;
            user ??= new User { Role = roleClaim ?? string.Empty };
            return new HashSet<string>(AdminSecurityHelper.ResolveEffectivePermissions(user, allRoles), StringComparer.OrdinalIgnoreCase);
        }
        public void Invalidate() => InvalidateCalls++;
    }

    private static (AdminSecurityService Service, InMemoryMongoRepository<User> Users, InMemoryMongoRepository<AdminAuditLog> Audits, StubPermissionCache Cache)
        CreateSut()
    {
        var users = new InMemoryMongoRepository<User>();
        var roles = new InMemoryMongoRepository<AdminRoleDefinition>(AdminSecurityHelper.GetDefaultRoleDefinitions());
        var audits = new InMemoryMongoRepository<AdminAuditLog>();
        var history = new InMemoryMongoRepository<AdminLoginHistory>();
        var cache = new StubPermissionCache(users, roles);
        var svc = new AdminSecurityService(users, roles, audits, history, cache);
        return (svc, users, audits, cache);
    }

    [Fact] // UTCID01 [N] -> TC-209
    public async Task UTCID01_CreateAdminAccount_ValidModerator_PersistsHashedAccountAndRecordsAudit()
    {
        var (svc, users, audits, cache) = CreateSut();

        var res = await svc.CreateAdminAccountAsync(
            new CreateAdminAccountRequestDto("mod_ops", "StrongMod@2026", "mod@pactkeeper.test", "Moderator", "Onboard game ops"),
            "admin_actor", "Admin");

        Assert.True(res.Success);
        Assert.Equal(201, res.StatusCode);
        Assert.Equal("Moderator", res.Data!.Role);
        Assert.Equal("ACTIVE", res.Data.Status);
        Assert.Equal(1, cache.InvalidateCalls);

        var saved = (await users.GetAllAsync()).Single(u => u.Username == "mod_ops");
        Assert.True(AdminSecurityHelper.VerifyPassword("StrongMod@2026", saved.PasswordHash));
        Assert.Contains(await audits.GetAllAsync(), a => a.Action == "ADMIN_ACCOUNT_CREATED" && a.TargetLabel == "mod_ops");
    }

    [Fact] // UTCID02 [A] -> TC-211
    public async Task UTCID02_CreateAdminAccount_ShortPasswordOrDuplicateUsername_RejectedWith400Or409()
    {
        var (svc, users, _, _) = CreateSut();
        await users.CreateAsync(new User { Username = "tech_dup", Role = "Technical Support", AccountStatus = "ACTIVE" });

        var shortPwd = await svc.CreateAdminAccountAsync(
            new CreateAdminAccountRequestDto("new_tech", "1234567", null, "Technical Support"),
            "admin_actor", "Admin");
        var dupUser = await svc.CreateAdminAccountAsync(
            new CreateAdminAccountRequestDto("tech_dup", "StrongPass@1", null, "Technical Support"),
            "admin_actor", "Admin");

        Assert.False(shortPwd.Success);
        Assert.Equal(400, shortPwd.StatusCode);
        Assert.False(dupUser.Success);
        Assert.Equal(409, dupUser.StatusCode);
    }

    [Fact] // UTCID03 [A]
    public async Task UTCID03_CreateAdminAccount_ReservedPlayerOrServerRole_RejectedWith400()
    {
        var (svc, _, _, _) = CreateSut();

        var playerRes = await svc.CreateAdminAccountAsync(
            new CreateAdminAccountRequestDto("bad_staff_1", "StrongPass@1", null, "Player"),
            "admin_actor", "Admin");
        var serverRes = await svc.CreateAdminAccountAsync(
            new CreateAdminAccountRequestDto("bad_staff_2", "StrongPass@1", null, "Server"),
            "admin_actor", "Admin");

        Assert.False(playerRes.Success);
        Assert.Equal(400, playerRes.StatusCode);
        Assert.False(serverRes.Success);
        Assert.Equal(400, serverRes.StatusCode);
    }

    [Fact] // UTCID04 [B] -> TC-210
    public async Task UTCID04_UpdateAccountRole_SelfRoleDemotion_BlockedWith400()
    {
        var (svc, users, _, _) = CreateSut();
        var admin = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "admin_self", Role = "Admin", AccountStatus = "ACTIVE" };
        await users.CreateAsync(admin);

        var res = await svc.UpdateAccountRoleAsync(
            admin.Id, admin.Id, new UpdateAdminAccountRoleRequestDto("Moderator", "Self demote"), "admin_self", "Admin");

        Assert.False(res.Success);
        Assert.Equal(400, res.StatusCode);
        Assert.Contains("own role", res.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID05 [N]
    public async Task UTCID05_UpdateAccountRole_ReassignTechSupportToModerator_UpdatesRoleAndIncrementsTokenVersion()
    {
        var (svc, users, audits, cache) = CreateSut();
        var adminId = ObjectId.GenerateNewId().ToString();
        var staff = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "staff_shift", Role = "Technical Support", AccountStatus = "ACTIVE", TokenVersion = 0 };
        await users.CreateAsync(staff);

        var res = await svc.UpdateAccountRoleAsync(
            staff.Id, adminId, new UpdateAdminAccountRoleRequestDto("Moderator", "Moved to Live Ops"), "admin_actor", "Admin");

        Assert.True(res.Success);
        Assert.Equal(200, res.StatusCode);
        Assert.Equal("Moderator", res.Data!.Role);
        Assert.Equal(1, (await users.GetByIdAsync(staff.Id))!.TokenVersion);
        Assert.Equal(1, cache.InvalidateCalls);
        Assert.Contains(await audits.GetAllAsync(), a => a.Action == "ADMIN_ROLE_ASSIGNED");
    }

    [Fact] // UTCID06 [B]
    public async Task UTCID06_UpdateAccountStatus_SelfLockBlockedButOtherStaffLockSucceeds()
    {
        var (svc, users, _, _) = CreateSut();
        var admin = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "admin_lock", Role = "Admin", AccountStatus = "ACTIVE" };
        var mod = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "mod_lock", Role = "Moderator", AccountStatus = "ACTIVE", TokenVersion = 0 };
        await users.CreateAsync(admin);
        await users.CreateAsync(mod);

        var selfRes = await svc.UpdateAccountStatusAsync(admin.Id, admin.Id, new UpdateAdminAccountStatusRequestDto("LOCKED", "oops"), "admin_lock", "Admin");
        var otherRes = await svc.UpdateAccountStatusAsync(mod.Id, admin.Id, new UpdateAdminAccountStatusRequestDto("LOCKED", "offboarding"), "admin_lock", "Admin");

        Assert.False(selfRes.Success);
        Assert.Equal(400, selfRes.StatusCode);
        Assert.True(otherRes.Success);
        Assert.Equal("LOCKED", (await users.GetByIdAsync(mod.Id))!.AccountStatus);
        Assert.Equal(1, (await users.GetByIdAsync(mod.Id))!.TokenVersion);
    }

    [Fact] // UTCID07 [B]
    public async Task UTCID07_DeleteAdminAccount_BlocksSelfDeleteAndLastActiveAdminDelete()
    {
        var (svc, users, _, _) = CreateSut();
        var soloAdmin = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "solo_admin", Role = "Admin", AccountStatus = "ACTIVE" };
        await users.CreateAsync(soloAdmin);

        var selfDel = await svc.DeleteAdminAccountAsync(soloAdmin.Id, soloAdmin.Id, "self", "solo_admin", "Admin");
        var lastAdminDel = await svc.DeleteAdminAccountAsync(soloAdmin.Id, ObjectId.GenerateNewId().ToString(), "remove last", "other_actor", "Admin");

        Assert.False(selfDel.Success);
        Assert.Equal(400, selfDel.StatusCode);
        Assert.False(lastAdminDel.Success);
        Assert.Equal(400, lastAdminDel.StatusCode);
        Assert.Contains("last active Admin", lastAdminDel.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID08 [N]
    public async Task UTCID08_GetEffectivePermissionsForActor_SeparatesAdminModeratorAndTechSupportBoundaries()
    {
        var (svc, users, _, _) = CreateSut();
        var admin = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "admin_perm", Role = "Admin", AccountStatus = "ACTIVE" };
        var mod = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "mod_perm", Role = "Moderator", AccountStatus = "ACTIVE" };
        var tech = new User { Id = ObjectId.GenerateNewId().ToString(), Username = "tech_perm", Role = "Technical Support", AccountStatus = "ACTIVE" };
        await users.CreateAsync(admin);
        await users.CreateAsync(mod);
        await users.CreateAsync(tech);

        var adminPerms = await svc.GetEffectivePermissionsForActorAsync(admin.Id, "Admin");
        var modPerms = await svc.GetEffectivePermissionsForActorAsync(mod.Id, "Moderator");
        var techPerms = await svc.GetEffectivePermissionsForActorAsync(tech.Id, "Technical Support");

        Assert.Contains("security.accounts", adminPerms);
        Assert.Contains("dashboard.view", adminPerms);
        Assert.Contains("balance.view", adminPerms);

        Assert.Contains("balance.view", modPerms);
        Assert.Contains("rewards.view", modPerms);
        Assert.Contains("players.ban", modPerms);
        Assert.DoesNotContain("security.accounts", modPerms);
        Assert.DoesNotContain("dashboard.view", modPerms);
        Assert.DoesNotContain("payments.view", modPerms);

        Assert.Contains("dashboard.view", techPerms);
        Assert.Contains("server.killswitch", techPerms);
        Assert.Contains("support.chat", techPerms);
        Assert.DoesNotContain("security.accounts", techPerms);
        Assert.DoesNotContain("balance.view", techPerms);
        Assert.DoesNotContain("events.view", techPerms);
    }
}
