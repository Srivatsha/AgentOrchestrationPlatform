// File: EfRunHistoryReader.cs
// The real implementation of IRunHistoryReader, against the real execution.RunHistory table.
// Kept in its own file/class (Readers/ folder) so each read port has exactly one, easy-to-audit
// implementation file, mirroring Application/Interfaces/'s names per the Project structure
// convention.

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
    /// 3. Otherwise project into the Application-layer RunSnapshot shape.
    /// </remarks>
    public async Task<RunSnapshot?> GetRunSnapshotAsync(RunId runId)
    {
        var record = await _dbContext.RunHistory
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RunId == runId.Value)
            .ConfigureAwait(false);

        return record is null
            ? null
            : new RunSnapshot(runId, new TenantId(record.TenantId), new WorkflowVersionId(record.WorkflowVersionId), record.Status);
    }
}
