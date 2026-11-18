// File: EfProjectReader.cs
// The concrete IProjectReader - the seam every other service depends on to validate a ProjectId
// (component-technical-specification.md §15's DIP note), and the single most
// security-sensitive file in this chunk (security-agent is a mandatory additional reviewer for
// exactly this file's behavior).
//
// WHY CROSS-TENANT PROBING IS CLOSED WITH ZERO SPECIAL-CASE CODE. ProjectRecord implements
// IHasTenant and carries a real TenantId column, so ProjectsDbContext's OnModelCreating attaches
// the Multi-Tenancy library's real global query filter directly to the `Projects` DbSet (see that
// file's header). Every query below runs through that filtered DbSet - never
// IgnoreQueryFilters() - so a projectId belonging to a different tenant is excluded by the SAME
// WHERE clause that excludes a projectId that does not exist anywhere at all. FindAsync therefore
// does not need an explicit "if wrong tenant, also return null" branch: there is structurally
// nothing left behind that filter to distinguish the two cases on, which is a stronger guarantee
// than a hand-rolled per-query check that a future edit could accidentally bypass.

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;
using AgentPlatform.ProjectsService.Domain.Enums;
using AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IProjectReader"/>.</summary>
public sealed class EfProjectReader : IProjectReader
{
    private readonly ProjectsDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfProjectReader(ProjectsDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query projects.Projects by ProjectId through the ambient-tenant-filtered DbSet.
    /// 2. A miss - genuinely nonexistent OR a different tenant's row, structurally
    ///    indistinguishable here - returns null. See this file's header.
    /// </remarks>
    public async Task<ProjectSummary?> FindAsync(Guid projectId)
    {
        var record = await _db.Projects
            .SingleOrDefaultAsync(p => p.ProjectId == projectId)
            .ConfigureAwait(false);

        return record is null ? null : ToSummary(record);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query every Active project visible to the ambient tenant, ordered by name - "the default
    ///    active projects list" IProjectService.ArchiveAsync's own remarks describe archiving as
    ///    hiding a project from. Archived projects remain reachable only via FindAsync (direct id
    ///    lookup), never via this default listing - this chunk's one interpretation of a single,
    ///    unparameterized list method standing in for "the default list" view.
    /// </remarks>
    public async Task<IReadOnlyList<ProjectSummary>> ListForTenantAsync()
    {
        var activeStatusId = ProjectStatus.Active.ToStatusId();

        var records = await _db.Projects
            .Where(p => p.StatusId == activeStatusId)
            .OrderBy(p => p.Name)
            .ToListAsync()
            .ConfigureAwait(false);

        return records.Select(ToSummary).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Filter the ambient tenant's projects by the requested status (Active or Archived).
    /// 2. Unless the scope is unrestricted, restrict to the scope's project ids in the query itself.
    /// </remarks>
    public async Task<IReadOnlyList<ProjectSummary>> ListAsync(ProjectAccessScope scope, bool archived)
    {
        var statusId = (archived ? ProjectStatus.Archived : ProjectStatus.Active).ToStatusId();
        var query = _db.Projects.Where(p => p.StatusId == statusId);

        if (!scope.Unrestricted)
        {
            var ids = scope.ProjectIds.ToList();
            query = query.Where(p => ids.Contains(p.ProjectId));
        }

        var records = await query.OrderBy(p => p.Name).ToListAsync().ConfigureAwait(false);
        return records.Select(ToSummary).ToList();
    }

    /// <summary>Maps one EF-mapped <see cref="ProjectRecord"/> to its read-side <see cref="ProjectSummary"/>.</summary>
    /// <param name="record">The record read back from the database.</param>
    private static ProjectSummary ToSummary(ProjectRecord record) => new(
        record.ProjectId,
        record.TenantId.Value,
        record.Name,
        record.Description,
        ProjectStatusExtensions.ParseStatusId(record.StatusId).ToString(),
        record.CreatedBy,
        record.CreatedAt);
}
