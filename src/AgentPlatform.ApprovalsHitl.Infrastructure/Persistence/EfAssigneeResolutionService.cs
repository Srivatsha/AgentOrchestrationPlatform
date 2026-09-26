// File: EfAssigneeResolutionService.cs
// The concrete IAssigneeResolutionService, resolving against the real tenancy.Users/
// tenancy.TenantUserRoles/tenancy.Roles schema. Every method takes an explicit tenantId
// parameter and never touches the ambient ITenantContextAccessor - see the interface's own file
// header for why (it is called from both a request-scoped caller and the tenant-free SLA sweep).
// None of the three tables queried here (Users/Roles/TenantUserRoles) implement IHasTenant, so
// there is no global filter interaction to reason about at all - every scope comes from the
// explicit tenantId parameter alone.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>EF Core-backed <see cref="IAssigneeResolutionService"/>.</summary>
public sealed class EfAssigneeResolutionService : IAssigneeResolutionService
{
    private readonly ApprovalsHitlDbContext _db;

    /// <summary>Creates the resolution service.</summary>
    /// <param name="db">The EF Core context <c>tenancy.Users</c>/<c>Roles</c>/<c>TenantUserRoles</c> are read through.</param>
    public EfAssigneeResolutionService(ApprovalsHitlDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. For a User rule, look up exactly that one tenancy.Users row (regardless of tenant - a
    ///    named user is a named user; tenancy.TenantUsers membership is not re-validated here,
    ///    matching this component's own scope of "resolve contact details," not "manage tenant
    ///    membership").
    /// 2. For a Role rule, join tenancy.Roles (by name) -> tenancy.TenantUserRoles (by tenantId +
    ///    roleId) -> tenancy.Users, returning every user holding that role in that tenant.
    /// </remarks>
    public async Task<IReadOnlyList<ResolvedAssignee>> ResolveAsync(AssigneeRule rule, Guid tenantId, CancellationToken cancellationToken)
    {
        if (rule.Kind == AssigneeKind.User)
        {
            var userId = Guid.Parse(rule.Identifier);
            var user = await _db.Users.SingleOrDefaultAsync(u => u.UserId == userId, cancellationToken).ConfigureAwait(false);
            return user is null ? Array.Empty<ResolvedAssignee>() : new[] { new ResolvedAssignee(new UserId(user.UserId), user.Email, user.DisplayName) };
        }

        var query =
            from role in _db.Roles
            where role.Name == rule.Identifier
            join membership in _db.TenantUserRoles on new { role.RoleId, TenantId = tenantId } equals new { membership.RoleId, membership.TenantId }
            join user in _db.Users on membership.UserId equals user.UserId
            select new ResolvedAssignee(new UserId(user.UserId), user.Email, user.DisplayName);

        return await query.ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> IsMemberAsync(AssigneeRule rule, Guid tenantId, UserId candidate, CancellationToken cancellationToken)
    {
        if (rule.Kind == AssigneeKind.User)
        {
            return Guid.TryParse(rule.Identifier, out var ruleUserId) && ruleUserId == candidate.Value;
        }

        return await (
            from role in _db.Roles
            where role.Name == rule.Identifier
            join membership in _db.TenantUserRoles on new { role.RoleId, TenantId = tenantId, UserId = candidate.Value } equals new { membership.RoleId, membership.TenantId, membership.UserId }
            select membership).AnyAsync(cancellationToken).ConfigureAwait(false);
    }
}
