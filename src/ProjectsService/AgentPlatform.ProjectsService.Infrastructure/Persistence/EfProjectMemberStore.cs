// File: EfProjectMemberStore.cs
// The concrete IProjectMemberStore. Every method resolves tenant visibility by joining against
// the real, ambient-tenant-filtered `_db.Projects` DbSet - the identical "resolve through the
// filtered parent" pattern EfApprovalTaskStore established for ApprovalTasks/RunHistory (see
// ProjectsDbContext.cs's header). UpsertAsync is a single atomic MERGE statement, never a
// read-then-decide-insert-or-update sequence, per data-engineer-agent.md's "Concurrency guards are
// conditional updates (WHERE Status = 'X'), never read-then-write" standard applied to an upsert
// instead of a plain update.
//
// LAST-OWNER GUARD (build-membership-hardening). UpsertAsync (persona change) and RemoveAsync each run in ONE
// transaction that first takes UPDLOCK, HOLDLOCK on the project row (lock order everywhere: the Projects row, then its
// ProjectMembers rows), then reads the project's Project Owner member rows WITH (UPDLOCK, HOLDLOCK), and refuses with
// LastProjectOwnerException when the target is the only owner and would stop being one. Because every membership write
// takes the parent lock first, two concurrent removals/demotions of the two owners serialize and the second sees the
// first's committed result, so zero owners is unreachable; the same lock order means no deadlock between the paths.
// No external call is made while the locks are held. The guard applies to every actor (Admin included) and to
// archived projects alike.
//
// UPSERTASYNC IS SELF-GUARDING (post-completion review #1, R5). RemoveAsync and ListAsync each AND
// a tenant-filtered `_db.Projects` check into their own query and are therefore self-guarding on
// their own; UpsertAsync's MERGE now matches that shape instead of relying solely on the
// Application layer's ProjectExistsInTenantAsync call as its only defense (the FK on ProjectId does
// NOT close this gap - it only requires the project to exist *somewhere*, with no tenant predicate).
// The MERGE's USING source is itself tenant-scoped (joins projects.Projects AND TenantId =
// the ambient tenant, read from this context's own TenantContextAccessor - no new dependency
// needed), so an out-of-tenant ProjectId yields an empty source and therefore zero affected rows -
// identically to a project that does not exist at all. The existing Application-layer check remains
// the first line of defense; this is the backstop for any future caller resolving
// IProjectMemberStore directly, bypassing the service (this is a public DI registration).

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IProjectMemberStore"/>.</summary>
public sealed class EfProjectMemberStore : IProjectMemberStore
{
    private readonly ProjectsDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfProjectMemberStore(ProjectsDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public Task<bool> ProjectExistsInTenantAsync(Guid projectId) =>
        _db.Projects.AnyAsync(p => p.ProjectId == projectId);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run ONE atomic MERGE statement keyed on the real primary key (ProjectId, UserId):
    ///    UPDATE the existing row's RoleId/AddedAt if a grant already exists, otherwise INSERT a
    ///    new one. This is the "conditional update, never read-then-write" discipline applied to
    ///    an upsert - two concurrent AddMemberAsync calls for the same (ProjectId, UserId) can
    ///    never race into a duplicate-key violation or a lost update, because SQL Server's own
    ///    row-level locking on this single statement serializes them.
    /// 2. Self-guarding (see this file's header, R5): the MERGE's USING source itself joins
    ///    projects.Projects filtered by ProjectId AND the ambient TenantId, so a ProjectId
    ///    belonging to a different tenant yields an empty source and therefore zero affected rows
    ///    - the WHEN NOT MATCHED INSERT reads its ProjectId/UserId from that same tenant-checked
    ///    source row, never from the raw, unchecked input parameters.
    /// </remarks>
    public async Task UpsertAsync(ProjectMember member)
    {
        var ambientTenantId = _db.TenantContextAccessor.Current.Value;

        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);
        try
        {
            // Last-owner guard (membership-hardening): lock the project, then refuse a persona change that demotes the last owner.
            if (!await LockProjectAsync(member.ProjectId, ambientTenantId).ConfigureAwait(false))
            {
                await transaction.RollbackAsync().ConfigureAwait(false);
                return;
            }

            if (!await IsOwnerPersonaAsync(member.PersonaRoleId).ConfigureAwait(false)
                && await IsLastOwnerAsync(member.ProjectId, member.UserId).ConfigureAwait(false))
            {
                await transaction.RollbackAsync().ConfigureAwait(false);
                throw new LastProjectOwnerException(member.ProjectId, member.UserId);
            }

            await _db.Database.ExecuteSqlInterpolatedAsync($@"
                MERGE projects.ProjectMembers WITH (HOLDLOCK) AS target
                USING (SELECT p.ProjectId, p.TenantId, {member.UserId} AS UserId
                       FROM projects.Projects p
                       WHERE p.ProjectId = {member.ProjectId}
                         AND p.TenantId  = {ambientTenantId}) AS source
                    ON target.ProjectId = source.ProjectId AND target.UserId = source.UserId
                WHEN MATCHED THEN
                    UPDATE SET RoleId = {member.PersonaRoleId}, AddedAt = {member.AddedAt.UtcDateTime}
                WHEN NOT MATCHED THEN
                    INSERT (ProjectId, TenantId, UserId, RoleId, AddedAt)
                    VALUES (source.ProjectId, source.TenantId, source.UserId, {member.PersonaRoleId}, {member.AddedAt.UtcDateTime});")
                .ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);
        }
        catch (SqlException ex) when (ex.Number is 547)
        {
            // FK_ProjectMembers_TenantUser (data-model-specification.md §4.1, escalation E2): the
            // USING source already proved the project exists in the ambient tenant, so a 547 here
            // means member.UserId has no tenancy.TenantUsers row for that tenant - a real user who
            // simply does not belong to this tenant, not a nonexistent one (that would violate
            // tenancy.Users's own FK instead, surfacing as a different constraint name).
            throw new ProjectMemberNotInTenantException(member.ProjectId, member.UserId, ambientTenantId, ex);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run ONE conditional DELETE, ANDed with an EXISTS subquery against the ambient-tenant-
    ///    filtered `_db.Projects` - a project belonging to a different tenant (or no project at
    ///    all) yields zero affected rows, identically to a user who was simply never a member.
    /// </remarks>
    public async Task<bool> RemoveAsync(Guid projectId, Guid userId)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);

        if (!await LockProjectAsync(projectId, _db.TenantContextAccessor.Current.Value).ConfigureAwait(false))
        {
            await transaction.RollbackAsync().ConfigureAwait(false);
            return false;
        }

        if (await IsLastOwnerAsync(projectId, userId).ConfigureAwait(false))
        {
            await transaction.RollbackAsync().ConfigureAwait(false);
            throw new LastProjectOwnerException(projectId, userId);
        }

        var rowsAffected = await _db.ProjectMembers
            .Where(m => m.ProjectId == projectId
                     && m.UserId == userId
                     && _db.Projects.Any(p => p.ProjectId == m.ProjectId))
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);

        await transaction.CommitAsync().ConfigureAwait(false);
        return rowsAffected > 0;
    }

    /// <summary>
    /// Takes an update lock on the project row (the parent), held until the surrounding transaction ends. Every membership
    /// write takes this lock FIRST (documented lock order: Projects row, then ProjectMembers rows), so two concurrent
    /// removals or demotions on one project run one after the other and the second sees the first's committed result.
    /// </summary>
    /// <param name="projectId">The project.</param>
    /// <param name="tenantId">The ambient tenant (a foreign-tenant project is not found, exactly like a missing one).</param>
    /// <returns>True when the project exists in the tenant and is now locked.</returns>
    /// <remarks>
    /// Steps:
    /// 1. SELECT the project row WITH (UPDLOCK, HOLDLOCK) filtered by project and tenant.
    /// 2. A row means the lock is held; no row means no such project in this tenant.
    /// </remarks>
    private async Task<bool> LockProjectAsync(Guid projectId, Guid tenantId) =>
        await _db.Database
            .SqlQuery<int>($"SELECT 1 AS Value FROM projects.Projects WITH (UPDLOCK, HOLDLOCK) WHERE ProjectId = {projectId} AND TenantId = {tenantId}")
            .ToListAsync()
            .ConfigureAwait(false) is { Count: > 0 };

    /// <summary>Whether a persona id is the Project Owner persona.</summary>
    /// <param name="roleId">The persona (role) id.</param>
    /// <returns>True when the role's name is Project Owner.</returns>
    private async Task<bool> IsOwnerPersonaAsync(Guid roleId)
    {
        var owner = LastProjectOwnerException.ProjectOwnerPersonaName;
        return await _db.Database
            .SqlQuery<int>($"SELECT 1 AS Value FROM tenancy.Roles WHERE RoleId = {roleId} AND Name = {owner}")
            .AnyAsync()
            .ConfigureAwait(false);
    }

    /// <summary>Whether a user is currently an owner of the project and the only one. Must run inside the transaction holding <see cref="LockProjectAsync"/>.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The member being removed or demoted.</param>
    /// <returns>True when removing or demoting the user would leave the project with no owner.</returns>
    /// <remarks>
    /// Steps:
    /// 1. List the project's member rows carrying the Project Owner persona, locking them (UPDLOCK, HOLDLOCK) so no owner row can change under us.
    /// 2. Last owner = exactly one owner row exists and it is the target user.
    /// </remarks>
    private async Task<bool> IsLastOwnerAsync(Guid projectId, Guid userId)
    {
        var owner = LastProjectOwnerException.ProjectOwnerPersonaName;
        var owners = await _db.Database
            .SqlQuery<Guid>($@"SELECT pm.UserId AS Value
                               FROM projects.ProjectMembers pm WITH (UPDLOCK, HOLDLOCK)
                               JOIN tenancy.Roles r ON r.RoleId = pm.RoleId
                               WHERE pm.ProjectId = {projectId} AND r.Name = {owner}")
            .ToListAsync()
            .ConfigureAwait(false);

        return owners.Count == 1 && owners[0] == userId;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query projects.ProjectMembers by ProjectId, ANDed with an EXISTS subquery against the
    ///    tenant-filtered `_db.Projects` DbSet - the ambient tenant's filter applies automatically
    ///    to that subquery reference, so a project belonging to a different tenant yields an empty
    ///    list rather than another tenant's membership data.
    /// 2. Read the members' display names with one parameterized query joining tenancy.TenantUsers on the explicit
    ///    ambient tenant, so a user is named only through a membership of THIS tenant (never another tenant's directory row).
    /// 3. A member with no directory row in the tenant keeps a null name (the Console then falls back to its own label).
    /// </remarks>
    public async Task<IReadOnlyList<ProjectMember>> ListAsync(Guid projectId)
    {
        var records = await _db.ProjectMembers
            .Where(m => m.ProjectId == projectId && _db.Projects.Any(p => p.ProjectId == m.ProjectId))
            .ToListAsync()
            .ConfigureAwait(false);

        if (records.Count == 0)
        {
            return Array.Empty<ProjectMember>();
        }

        var tenantId = _db.TenantContextAccessor.Current.Value;
        var names = await _db.Database
            .SqlQuery<MemberNameRow>($@"SELECT u.UserId AS UserId, u.DisplayName AS DisplayName
                                        FROM projects.ProjectMembers pm
                                        JOIN tenancy.TenantUsers tu ON tu.UserId = pm.UserId AND tu.TenantId = {tenantId}
                                        JOIN tenancy.Users u ON u.UserId = tu.UserId
                                        WHERE pm.ProjectId = {projectId}")
            .ToListAsync()
            .ConfigureAwait(false);
        var nameByUser = names.ToDictionary(n => n.UserId, n => n.DisplayName);

        return records.Select(r => ToDomain(r) with { DisplayName = nameByUser.TryGetValue(r.UserId, out var name) ? name : null }).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Scope the members to the project AND the tenant-filtered Projects set (as <see cref="ListAsync"/> does).
    /// 2. Count them, then take the page with ORDER BY AddedAt, UserId and Skip/Take (OFFSET/FETCH).
    /// 3. Read display names for only that page's users, through the explicit ambient tenant's TenantUsers rows.
    /// </remarks>
    public async Task<ProjectMemberPage> ListPageAsync(Guid projectId, int page, int pageSize)
    {
        var size = Math.Clamp(pageSize, 1, 100);
        var skip = (int)Math.Min((long)(Math.Max(page, 1) - 1) * size, int.MaxValue);
        var scoped = _db.ProjectMembers.Where(m => m.ProjectId == projectId && _db.Projects.Any(p => p.ProjectId == m.ProjectId));
        var total = await scoped.CountAsync().ConfigureAwait(false);
        var records = await scoped.OrderBy(m => m.AddedAt).ThenBy(m => m.UserId).Skip(skip).Take(size).ToListAsync().ConfigureAwait(false);
        if (records.Count == 0)
        {
            return new ProjectMemberPage(Array.Empty<ProjectMember>(), total);
        }

        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pageIds = string.Join(',', records.Select(r => r.UserId));
        var names = await _db.Database
            .SqlQuery<MemberNameRow>($@"SELECT u.UserId AS UserId, u.DisplayName AS DisplayName
                                        FROM tenancy.TenantUsers tu
                                        JOIN tenancy.Users u ON u.UserId = tu.UserId
                                        WHERE tu.TenantId = {tenantId}
                                          AND tu.UserId IN (SELECT TRY_CAST(s.value AS uniqueidentifier) FROM STRING_SPLIT({pageIds}, ',') s)")
            .ToListAsync()
            .ConfigureAwait(false);
        var nameByUser = names.ToDictionary(n => n.UserId, n => n.DisplayName);
        var items = records.Select(r => ToDomain(r) with { DisplayName = nameByUser.TryGetValue(r.UserId, out var name) ? name : null }).ToList();
        return new ProjectMemberPage(items, total);
    }

    /// <summary>One (user, display name) row of the member-name read.</summary>
    /// <param name="UserId">The user.</param>
    /// <param name="DisplayName">Their display name.</param>
    private sealed record MemberNameRow(Guid UserId, string DisplayName);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Look the id up in tenancy.Roles restricted to the allowed member persona names (fixed list in
    ///    ProjectMemberPersonaNotAllowedException.AllowedPersonaNames, passed as one parameter and split in SQL).
    /// 2. Assignable only when a row comes back.
    /// </remarks>
    public async Task<bool> IsAssignableMemberPersonaAsync(Guid personaRoleId)
    {
        var names = string.Join(",", ProjectMemberPersonaNotAllowedException.AllowedPersonaNames);
        return await _db.Database.SqlQuery<Guid>($@"SELECT RoleId AS Value FROM tenancy.Roles WHERE RoleId = {personaRoleId} AND Name IN (SELECT s.value FROM STRING_SPLIT({names}, ',') s)")
            .AnyAsync()
            .ConfigureAwait(false);
    }

    /// <summary>Maps one EF-mapped <see cref="ProjectMemberRecord"/> to its <see cref="ProjectMember"/> DTO.</summary>
    /// <param name="record">The record read back from the database.</param>
    private static ProjectMember ToDomain(ProjectMemberRecord record) =>
        new(record.ProjectId, record.UserId, record.RoleId, record.AddedAt);
}
