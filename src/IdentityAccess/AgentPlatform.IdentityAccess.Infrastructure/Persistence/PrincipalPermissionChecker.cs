// File: PrincipalPermissionChecker.cs
// The real IPrincipalPermissionChecker. Users: delegated unchanged to the section 18 IPermissionChecker
// (database personas, request-scoped cache). Services: the service permission set in
// tenancy.ServiceAccountPermissions, joined to an ACTIVE tenancy.ServiceAccounts row, cached per request like the
// user path. Fails closed and never throws.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Answers permission questions for user and service principals. Register scoped (its cache is per request).</summary>
public sealed class PrincipalPermissionChecker : IPrincipalPermissionChecker
{
    private readonly IPermissionChecker _userChecker;
    private readonly IdentityAccessDbContext _db;
    private readonly ILogger<PrincipalPermissionChecker> _logger;
    private readonly Dictionary<(Guid ServiceAccountId, string Code), bool> _serviceCache = new();

    /// <summary>Creates the checker.</summary>
    /// <param name="userChecker">The persona-backed user checker.</param>
    /// <param name="db">The IdentityAccess context (service permission tables).</param>
    /// <param name="logger">Logger for fail-closed events.</param>
    public PrincipalPermissionChecker(IPermissionChecker userChecker, IdentityAccessDbContext db, ILogger<PrincipalPermissionChecker> logger)
    {
        _userChecker = userChecker;
        _db = db;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> HasPermissionAsync(CallerPrincipal principal, string permissionCode)
    {
        if (principal is null || string.IsNullOrWhiteSpace(permissionCode))
        {
            return false;
        }

        try
        {
            switch (principal.Kind)
            {
                case PrincipalKind.User when principal.UserId is { } userId:
                    return await _userChecker.HasPermissionAsync(principal.TenantId, userId, permissionCode).ConfigureAwait(false);

                case PrincipalKind.Service when principal.ServiceAccountId is { } accountId:
                    return await HasServicePermissionAsync(accountId, permissionCode).ConfigureAwait(false);

                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Permission lookup failed for a {Kind} principal; answering false.", principal.Kind);
            return false;
        }
    }

    private async Task<bool> HasServicePermissionAsync(Guid serviceAccountId, string permissionCode)
    {
        var key = (serviceAccountId, permissionCode);
        if (_serviceCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var granted = await _db.ServiceAccountPermissions.AsNoTracking()
            .AnyAsync(p => p.ServiceAccountId == serviceAccountId
                        && p.PermissionCode == permissionCode
                        && _db.ServiceAccounts.Any(a => a.ServiceAccountId == p.ServiceAccountId && a.IsActive))
            .ConfigureAwait(false);
        _serviceCache[key] = granted;
        return granted;
    }
}
