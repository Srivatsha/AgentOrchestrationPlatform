// File: EfProjectMemberStore.cs
// The concrete IProjectMemberStore. Every method resolves tenant visibility by joining against
// the real, ambient-tenant-filtered `_db.Projects` DbSet - the identical "resolve through the
// filtered parent" pattern EfApprovalTaskStore established for ApprovalTasks/RunHistory (see
// ProjectsDbContext.cs's header). UpsertAsync is a single atomic MERGE statement, never a
// read-then-decide-insert-or-update sequence, per data-engineer-agent.md's "Concurrency guards are
// conditional updates (WHERE Status = 'X'), never read-then-write" standard applied to an upsert
// instead of a plain update.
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

        try
        {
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
        var rowsAffected = await _db.ProjectMembers
            .Where(m => m.ProjectId == projectId
                     && m.UserId == userId
                     && _db.Projects.Any(p => p.ProjectId == m.ProjectId))
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);

        return rowsAffected > 0;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query projects.ProjectMembers by ProjectId, ANDed with an EXISTS subquery against the
    ///    tenant-filtered `_db.Projects` DbSet - the ambient tenant's filter applies automatically
    ///    to that subquery reference, so a project belonging to a different tenant yields an empty
    ///    list rather than another tenant's membership data.
    /// </remarks>
    public async Task<IReadOnlyList<ProjectMember>> ListAsync(Guid projectId)
    {
        var records = await _db.ProjectMembers
            .Where(m => m.ProjectId == projectId && _db.Projects.Any(p => p.ProjectId == m.ProjectId))
            .ToListAsync()
            .ConfigureAwait(false);

        return records.Select(ToDomain).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Look the id up in tenancy.Roles restricted to the four allowed member persona names (fixed list, passed as parameters).
    /// 2. Assignable only when a row comes back.
    /// </remarks>
    public async Task<bool> IsAssignableMemberPersonaAsync(Guid personaRoleId)
    {
        var names = ProjectMemberPersonaNotAllowedException.AllowedPersonaNames;
        return await _db.Database.SqlQuery<Guid>($@"SELECT RoleId AS Value FROM tenancy.Roles WHERE RoleId = {personaRoleId} AND Name IN ({names[0]}, {names[1]}, {names[2]}, {names[3]})")
            .AnyAsync()
            .ConfigureAwait(false);
    }

    /// <summary>Maps one EF-mapped <see cref="ProjectMemberRecord"/> to its <see cref="ProjectMember"/> DTO.</summary>
    /// <param name="record">The record read back from the database.</param>
    private static ProjectMember ToDomain(ProjectMemberRecord record) =>
        new(record.ProjectId, record.UserId, record.RoleId, record.AddedAt);
}
