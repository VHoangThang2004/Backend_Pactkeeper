using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using GameInventoryApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GameInventoryApi.Services;

public interface IRolePermissionCache
{
    Task<HashSet<string>> GetEffectivePermissionsAsync(string? userId, string? roleClaim);
    void Invalidate();
}

/// <summary>
/// Lightweight in-memory cache of AdminRoles with immediate invalidation when RBAC changes in /security.
/// Allows dynamic permission edits in MongoDB to take effect on Backend APIs immediately without re-login.
/// </summary>
public class RolePermissionCache : IRolePermissionCache
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(15);
    private readonly IMongoCollection<AdminRoleDefinition> _rolesCollection;
    private readonly IMongoCollection<User> _usersCollection;
    private readonly SemaphoreSlim _rolesLock = new(1, 1);

    private List<AdminRoleDefinition>? _cachedRoles;
    private DateTime _rolesExpiresAtUtc = DateTime.MinValue;

    public RolePermissionCache(IMongoDatabase database)
    {
        _rolesCollection = database.GetCollection<AdminRoleDefinition>("AdminRoles");
        _usersCollection = database.GetCollection<User>("Users");
    }

    public void Invalidate()
    {
        _rolesExpiresAtUtc = DateTime.MinValue;
        _cachedRoles = null;
    }

    private async Task<List<AdminRoleDefinition>> GetRolesCachedAsync()
    {
        var now = DateTime.UtcNow;
        var current = _cachedRoles;
        if (current != null && now < _rolesExpiresAtUtc)
        {
            return current;
        }

        await _rolesLock.WaitAsync();
        try
        {
            if (_cachedRoles != null && DateTime.UtcNow < _rolesExpiresAtUtc)
            {
                return _cachedRoles;
            }

            var loaded = await _rolesCollection.Find(Builders<AdminRoleDefinition>.Filter.Empty).ToListAsync();
            _cachedRoles = loaded;
            _rolesExpiresAtUtc = DateTime.UtcNow.Add(CacheTtl);
            return loaded;
        }
        finally
        {
            _rolesLock.Release();
        }
    }

    public async Task<HashSet<string>> GetEffectivePermissionsAsync(string? userId, string? roleClaim)
    {
        var roles = await GetRolesCachedAsync();
        User? dbUser = null;

        if (!string.IsNullOrWhiteSpace(userId) && ObjectId.TryParse(userId, out _))
        {
            dbUser = await _usersCollection
                .Find(u => u.Id == userId)
                .FirstOrDefaultAsync();
        }

        if (dbUser != null)
        {
            if (dbUser.IsBanned || AdminSecurityHelper.NormalizeAccountStatus(dbUser.AccountStatus) != "ACTIVE")
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            var effective = AdminSecurityHelper.ResolveEffectivePermissions(dbUser, roles);
            return new HashSet<string>(effective, StringComparer.OrdinalIgnoreCase);
        }

        var normalizedRole = AdminSecurityHelper.NormalizeRoleName(roleClaim);
        if (string.IsNullOrEmpty(normalizedRole) ||
            string.Equals(normalizedRole, "Player", StringComparison.OrdinalIgnoreCase))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var syntheticUser = new User { Role = normalizedRole };
        var fallbackPerms = AdminSecurityHelper.ResolveEffectivePermissions(syntheticUser, roles);
        return new HashSet<string>(fallbackPerms, StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public IReadOnlyList<string> RequiredAnyPermissions { get; }
    public bool AllowServer { get; }

    public PermissionRequirement(IReadOnlyList<string> requiredAnyPermissions, bool allowServer)
    {
        RequiredAnyPermissions = requiredAnyPermissions;
        AllowServer = allowServer;
    }
}

/// <summary>
/// Authorizes staff endpoints dynamically against MongoDB AdminRoles permissions (OR semantics when multiple keys are given).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute : AuthorizeAttribute
{
    public const string PolicyPrefix = "Perm:";
    public const string PolicyServerPrefix = "PermOrServer:";

    public RequirePermissionAttribute(params string[] anyPermissions)
        : this(allowServer: false, anyPermissions)
    {
    }

    public RequirePermissionAttribute(bool allowServer, params string[] anyPermissions)
    {
        var joined = string.Join(",", anyPermissions.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));
        Policy = $"{(allowServer ? PolicyServerPrefix : PolicyPrefix)}{joined}";
    }
}

public sealed class PermissionPolicyProvider : IAuthorizationPolicyProvider
{
    private readonly DefaultAuthorizationPolicyProvider _fallback;

    public PermissionPolicyProvider(IOptions<AuthorizationOptions> options)
    {
        _fallback = new DefaultAuthorizationPolicyProvider(options);
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _fallback.GetDefaultPolicyAsync();

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _fallback.GetFallbackPolicyAsync();

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        var isServerAllowed = policyName.StartsWith(RequirePermissionAttribute.PolicyServerPrefix, StringComparison.Ordinal);
        var isRegularPerm = !isServerAllowed && policyName.StartsWith(RequirePermissionAttribute.PolicyPrefix, StringComparison.Ordinal);

        if (isServerAllowed || isRegularPerm)
        {
            var prefix = isServerAllowed
                ? RequirePermissionAttribute.PolicyServerPrefix
                : RequirePermissionAttribute.PolicyPrefix;

            var perms = policyName[prefix.Length..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var policy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(perms, isServerAllowed))
                .Build();

            return Task.FromResult<AuthorizationPolicy?>(policy);
        }

        return _fallback.GetPolicyAsync(policyName);
    }
}

public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly IRolePermissionCache _permissionCache;

    public PermissionAuthorizationHandler(IRolePermissionCache permissionCache)
    {
        _permissionCache = permissionCache;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var roleClaim = context.User.FindFirstValue(ClaimTypes.Role);
        var normalizedRole = AdminSecurityHelper.NormalizeRoleName(roleClaim);

        if (string.Equals(normalizedRole, "Server", StringComparison.OrdinalIgnoreCase))
        {
            if (requirement.AllowServer)
            {
                context.Succeed(requirement);
            }
            return;
        }

        if (string.Equals(normalizedRole, "Player", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        var effectivePerms = await _permissionCache.GetEffectivePermissionsAsync(userId, normalizedRole);
        if (requirement.RequiredAnyPermissions.Any(effectivePerms.Contains))
        {
            context.Succeed(requirement);
        }
    }
}
