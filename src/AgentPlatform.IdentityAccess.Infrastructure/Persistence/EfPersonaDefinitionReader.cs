// File: EfPersonaDefinitionReader.cs
// The concrete IPersonaDefinitionReader. Every method here is a plain, read-only query against the
// tenant-agnostic catalog tables (tenancy.Roles/Permissions/RolePermissions) or, for
// ListPersonasForUserAsync/HasPermissionAsync, those joined against the tenant-scoped
// tenancy.TenantUserRoles with an EXPLICIT tenantId parameter (never an ambient one - see
// IdentityAccessDbContext.cs's header).

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>EF Core-backed <see cref="IPersonaDefinitionReader"/>.</summary>
public sealed class EfPersonaDefinitionReader : IPersonaDefinitionReader
{
    private readonly IdentityAccessDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The EF Core context.</param>
    public EfPersonaDefinitionReader(IdentityAccessDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read every tenancy.Roles row (all five personas after this chunk's migration: the four
    ///    pre-existing ones plus Project Owner).
    /// 2. Read every (RoleId, Code) grant pair via a RolePermissions/Permissions join.
    /// 3. Assemble one Persona per role, attaching its full (possibly empty) permission-code set.
    /// </remarks>
    public async Task<IReadOnlyList<Persona>> ListAllPersonasAsync()
    {
        var roles = await _db.Roles.AsNoTracking().ToListAsync().ConfigureAwait(false);
        var grants = await QueryGrants(_db.RolePermissions).ConfigureAwait(false);

        return AssemblePersonas(roles, grants);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the RoleIds tenancy.TenantUserRoles actually assigns to this (tenantId, userId) pair.
    /// 2. Short-circuit to an empty list if none - this user holds no persona in this tenant.
    /// 3. Resolve those RoleIds' own Name and full grant set, exactly like ListAllPersonasAsync but
    ///    scoped to the assigned subset.
    /// </remarks>
    public async Task<IReadOnlyList<Persona>> ListPersonasForUserAsync(Guid tenantId, Guid userId)
    {
        var assignedRoleIds = await _db.TenantUserRoles
            .Where(t => t.TenantId == tenantId && t.UserId == userId)
            .Select(t => t.RoleId)
            .ToListAsync()
            .ConfigureAwait(false);

        if (assignedRoleIds.Count == 0)
        {
            return Array.Empty<Persona>();
        }

        var roles = await _db.Roles.AsNoTracking()
            .Where(r => assignedRoleIds.Contains(r.RoleId))
            .ToListAsync()
            .ConfigureAwait(false);

        var grants = await QueryGrants(_db.RolePermissions.Where(rp => assignedRoleIds.Contains(rp.RoleId)))
            .ConfigureAwait(false);

        return AssemblePersonas(roles, grants);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. A single EXISTS-shaped query joining TenantUserRoles -> RolePermissions -> Permissions,
    ///    filtered to the given (tenantId, userId, permissionCode) triple.
    /// 2. No matching row (unknown user, unknown code, unknown tenant, or a genuinely-denied grant)
    ///    yields false uniformly - never an exception, per component spec §18's LSP discussion.
    /// </remarks>
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        (from tur in _db.TenantUserRoles
         join rp in _db.RolePermissions on tur.RoleId equals rp.RoleId
         join p in _db.Permissions on rp.PermissionId equals p.PermissionId
         where tur.TenantId == tenantId && tur.UserId == userId && p.Code == permissionCode
         select 1)
        .AnyAsync();

    /// <summary>Joins a RolePermissions sequence against Permissions to produce (RoleId, Code) pairs.</summary>
    private async Task<List<(Guid RoleId, string Code)>> QueryGrants(IQueryable<Records.RolePermissionRecord> rolePermissions)
    {
        var rows = await (from rp in rolePermissions
                           join p in _db.Permissions on rp.PermissionId equals p.PermissionId
                           select new { rp.RoleId, p.Code })
            .AsNoTracking()
            .ToListAsync()
            .ConfigureAwait(false);

        return rows.Select(x => (x.RoleId, x.Code)).ToList();
    }

    /// <summary>Assembles <see cref="Persona"/> records from roles and their (RoleId, Code) grant pairs.</summary>
    private static IReadOnlyList<Persona> AssemblePersonas(List<Records.RoleRecord> roles, List<(Guid RoleId, string Code)> grants)
    {
        var codesByRole = grants
            .GroupBy(g => g.RoleId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Code).OrderBy(c => c, StringComparer.Ordinal).ToList());

        return roles
            .Select(r => new Persona(r.RoleId, r.Name, codesByRole.TryGetValue(r.RoleId, out var codes) ? codes : Array.Empty<string>()))
            .ToList();
    }
}
