// File: EfRunHistoryReader.cs
// The real implementation of IRunHistoryReader, against the real execution.RunHistory table.
// Kept in its own file/class (Readers/ folder) so each read port has exactly one, easy-to-audit
// implementation file, mirroring Application/Interfaces/'s names per the Project structure
// convention.
// build-project-connections D4: the snapshot also carries the run's ProjectId, read with the SAME tenant join the Runner's SqlRunAttributionReader uses (execution.RunHistory -> registry.WorkflowVersions ->
// registry.WorkflowDefinitions, the definition's tenant must equal the run's tenant); a run whose definition is not found for its tenant is returned as unknown (null: fail closed).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;

/// <summary>Reads run status directly from the real, shared <c>execution.RunHistory</c> table.</summary>
public sealed class EfRunHistoryReader : IRunHistoryReader
{
    private readonly CredentialBrokerDbContext _dbContext;

    /// <summary>Creates the reader over the given <see cref="CredentialBrokerDbContext"/>.</summary>
    /// <param name="dbContext">The narrow DbContext mapped to this component's four tables.</param>
    public EfRunHistoryReader(CredentialBrokerDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Query execution.RunHistory by primary key, AsNoTracking (this reader never mutates
    ///    the row, so there is no reason to pay for EF's change-tracking machinery).
    /// 2. Return null if no row exists - the caller (PolicyEvaluatorService) treats that
    ///    identically to "not Running," never as "trust the caller instead."
    /// 3. Read the run's project through the workflow version and definition with the tenant join (null for an ungrouped workflow).
    /// 4. Project into the Application-layer RunSnapshot shape.
    /// </remarks>
    public async Task<RunSnapshot?> GetRunSnapshotAsync(RunId runId)
    {
        var record = await _dbContext.RunHistory
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RunId == runId.Value)
            .ConfigureAwait(false);

        if (record is null)
        {
            return null;
        }

        var projectRows = await _dbContext.Database.SqlQuery<ProjectRow>($@"
SELECT w.ProjectId AS ProjectId
FROM execution.RunHistory rh
JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = rh.WorkflowVersionId
JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId AND w.TenantId = rh.TenantId
WHERE rh.RunId = {runId.Value} AND rh.TenantId = {record.TenantId}").ToListAsync().ConfigureAwait(false);
        if (projectRows.Count == 0)
        {
            // The run's definition was not found for the run's tenant: the project cannot be known, so the run is treated as unknown (fail closed) rather than as "outside a project".
            return null;
        }

        return new RunSnapshot(runId, new TenantId(record.TenantId), new WorkflowVersionId(record.WorkflowVersionId), record.Status, projectRows[0].ProjectId);
    }

    /// <summary>The shape of the project query's row.</summary>
    private sealed class ProjectRow
    {
        public Guid? ProjectId { get; set; }
    }
}
