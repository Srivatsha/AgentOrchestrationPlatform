// File: EfWorkflowProjectLookup.cs
// The concrete IWorkflowProjectLookup over the tenant-filtered, not-deleted WorkflowDefinitions DbSet.
// A version carries no tenant of its own, so it is resolved by joining to its (tenant-filtered) definition.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>EF Core-backed <see cref="IWorkflowProjectLookup"/>.</summary>
public sealed class EfWorkflowProjectLookup : IWorkflowProjectLookup
{
    private readonly WorkflowRegistryDbContext _db;

    /// <summary>Creates the lookup.</summary>
    /// <param name="db">The tenant-scoped registry context.</param>
    public EfWorkflowProjectLookup(WorkflowRegistryDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Select the project column of the active (not deleted) definition through the tenant filter.
    /// 2. No row means missing in this tenant.
    /// </remarks>
    public async Task<WorkflowProjectRef> OfWorkflowAsync(WorkflowId workflowId, CancellationToken ct)
    {
        var rows = await _db.ActiveWorkflowDefinitions.AsNoTracking()
            .Where(d => d.WorkflowId == workflowId.Value)
            .Select(d => new { d.ProjectId })
            .ToListAsync(ct).ConfigureAwait(false);

        return rows.Count == 0 ? new WorkflowProjectRef(false, null) : new WorkflowProjectRef(true, rows[0].ProjectId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Join the version to its active, tenant-filtered definition and select the project column.
    /// 2. No row means the version (or its workflow) is missing in this tenant.
    /// </remarks>
    public async Task<WorkflowProjectRef> OfVersionAsync(WorkflowVersionId versionId, CancellationToken ct)
    {
        var rows = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => v.WorkflowVersionId == versionId.Value)
            .Join(_db.ActiveWorkflowDefinitions, v => v.WorkflowId, d => d.WorkflowId, (v, d) => new { d.ProjectId })
            .ToListAsync(ct).ConfigureAwait(false);

        return rows.Count == 0 ? new WorkflowProjectRef(false, null) : new WorkflowProjectRef(true, rows[0].ProjectId);
    }
}
