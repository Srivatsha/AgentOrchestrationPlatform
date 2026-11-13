// File: EfProjectStore.cs
// The concrete IProjectStore. InsertAsync does not pre-check UQ_Projects_Tenant_Name before
// inserting (a check-then-insert would itself be a read-then-write race on the very constraint
// it's trying to protect) - it lets the real database UNIQUE constraint be the actual backstop,
// translating the specific SqlException it raises into ProjectNameAlreadyExistsException, matching
// build-web-api-gateway's EfIdempotencyStore.TryReserveAsync precedent for the identical class of
// problem.
//
// TryArchiveAsync is this chunk's one Atomic-transactions-critical method: a single
// ExecuteUpdateAsync statement, never a load-mutate-SaveChanges sequence, so a genuinely concurrent
// double-archive call can only ever produce rowsAffected in {0, 1} - SQL Server's own row-level
// locking (not application code) decides which caller gets the 1. The diagnostic follow-up read
// that distinguishes AlreadyArchived from NotFound is a pure read with no mutation, so it cannot
// reintroduce the race the UPDATE already closed - the identical shape as
// EfApprovalTaskStore.TryResolveAsync.

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Domain.Entities;
using AgentPlatform.ProjectsService.Domain.Enums;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IProjectStore"/>.</summary>
public sealed class EfProjectStore : IProjectStore
{
    /// <summary>SQL Server error numbers for a UNIQUE index/constraint violation - matching
    /// build-web-api-gateway's EfIdempotencyStore.cs precedent for the identical translation.</summary>
    private static readonly int[] UniqueConstraintViolationErrorNumbers = { 2627, 2601 };

    /// <summary>The persona name given to a project's creator as their member row (the per-project owner persona).</summary>
    private const string ProjectOwnerPersonaName = "Project Owner";

    private readonly ProjectsDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfProjectStore(ProjectsDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Map the Domain Project to its ProjectRecord shape, Active by construction (Project.Create
    ///    never produces any other status).
    /// 2. Insert and save. A UNIQUE (TenantId, Name) violation surfaces as SqlException 2627/2601
    ///    (see this file's header) and is translated to ProjectNameAlreadyExistsException; any
    ///    other failure propagates unchanged.
    /// </remarks>
    public async Task InsertAsync(Project project)
    {
        var record = new ProjectRecord
        {
            ProjectId = project.ProjectId.Value,
            TenantId = new TenantId(project.TenantId),
            Name = project.Name,
            Description = project.Description,
            StatusId = project.Status.ToStatusId(),
            CreatedBy = project.CreatedBy,
            CreatedAt = project.CreatedAt.UtcDateTime,
        };

        _db.Projects.Add(record);

        // build-admin-users: the project row and the creator's Project Owner membership commit together.
        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);
        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);

            var memberRows = await _db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO projects.ProjectMembers (ProjectId, TenantId, UserId, RoleId, AddedAt)
                SELECT {project.ProjectId.Value}, {project.TenantId}, {project.CreatedBy}, r.RoleId, {project.CreatedAt.UtcDateTime}
                FROM tenancy.Roles r
                WHERE r.Name = {ProjectOwnerPersonaName};").ConfigureAwait(false);

            if (memberRows != 1)
            {
                throw new InvalidOperationException("The Project Owner persona is not seeded, so the creator cannot be made an owner of the new project.");
            }

            await transaction.CommitAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            throw new ProjectNameAlreadyExistsException(project.TenantId, project.Name, ex);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run ONE atomic UPDATE ... WHERE ProjectId = @id AND StatusId = Archived (tenant-filtered DbSet).
    /// 2. rowsAffected = 1 means this call performed the transition - return Restored.
    /// 3. Otherwise one diagnostic-only read distinguishes "already Active" from "not visible to this tenant".
    /// </remarks>
    public async Task<ProjectRestoreOutcome> TryRestoreAsync(Guid projectId)
    {
        var activeStatusId = ProjectStatus.Active.ToStatusId();
        var archivedStatusId = ProjectStatus.Archived.ToStatusId();

        var rowsAffected = await _db.Projects
            .Where(p => p.ProjectId == projectId && p.StatusId == archivedStatusId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.StatusId, activeStatusId))
            .ConfigureAwait(false);

        if (rowsAffected == 1)
        {
            return ProjectRestoreOutcome.Restored;
        }

        var visibleToTenant = await _db.Projects.AnyAsync(p => p.ProjectId == projectId).ConfigureAwait(false);
        return visibleToTenant ? ProjectRestoreOutcome.AlreadyActive : ProjectRestoreOutcome.NotFound;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run ONE atomic UPDATE ... WHERE ProjectId = @id AND StatusId = Active (through the
    ///    ambient-tenant-filtered DbSet) via ExecuteUpdateAsync.
    /// 2. rowsAffected = 1 means this call performed the transition - return Archived.
    /// 3. Otherwise, a single diagnostic-only follow-up read (no mutation, so it cannot
    ///    reintroduce the race step 1 already closed) distinguishes "already Archived in my
    ///    tenant" (AlreadyArchived) from "no such project visible to my tenant at all" (NotFound).
    /// </remarks>
    public async Task<ProjectArchiveOutcome> TryArchiveAsync(Guid projectId)
    {
        var activeStatusId = ProjectStatus.Active.ToStatusId();
        var archivedStatusId = ProjectStatus.Archived.ToStatusId();

        var rowsAffected = await _db.Projects
            .Where(p => p.ProjectId == projectId && p.StatusId == activeStatusId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.StatusId, archivedStatusId))
            .ConfigureAwait(false);

        if (rowsAffected == 1)
        {
            return ProjectArchiveOutcome.Archived;
        }

        var visibleToTenant = await _db.Projects.AnyAsync(p => p.ProjectId == projectId).ConfigureAwait(false);
        return visibleToTenant ? ProjectArchiveOutcome.AlreadyArchived : ProjectArchiveOutcome.NotFound;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the row through the tenant-filtered Projects DbSet via a tracked
    ///    SingleOrDefaultAsync - a miss means either the project genuinely doesn't exist or
    ///    belongs to a different tenant; both report NotFound, never distinguished.
    /// 2. Mutate Name/Description on the tracked entity and SaveChangesAsync - a UNIQUE
    ///    (TenantId, Name) violation surfaces as SqlException 2627/2601 (see this file's header)
    ///    and is translated to ProjectNameAlreadyExistsException, exactly like InsertAsync's own
    ///    identical translation.
    /// </remarks>
    public async Task<ProjectUpdateOutcome> UpdateAsync(Guid projectId, string name, string? description)
    {
        var record = await _db.Projects.SingleOrDefaultAsync(p => p.ProjectId == projectId).ConfigureAwait(false);
        if (record is null)
        {
            return ProjectUpdateOutcome.NotFound;
        }

        var tenantId = record.TenantId.Value;
        record.Name = name;
        record.Description = description;

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            throw new ProjectNameAlreadyExistsException(tenantId, name, ex);
        }

        return ProjectUpdateOutcome.Updated;
    }
}
