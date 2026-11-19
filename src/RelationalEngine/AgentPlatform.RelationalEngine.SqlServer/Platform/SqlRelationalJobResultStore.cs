// File: SqlRelationalJobResultStore.cs
// SQL implementation of IRelationalJobResultStore over connectors.RelationalIntrospectionJobs (threat model R42, R44, E5). Both operations are CONDITIONAL
// UPDATES (no read-then-write): the claim moves Pending to Running, the completion moves Running to Completed or Failed, each filtered by the job's own tenant,
// connection and revision, so a double claim, a double completion or a foreign job id changes nothing and reports false. It writes codes, counts and the
// metadata-only proposal text; it never writes a value read from a data row (introspection reads none, R43). It lives in the SqlServer adapter project because
// that is the only engine project allowed to reference the SQL driver. The platform restrictions (0049) let the Runner update a job but never create or delete one.

using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Claims and completes introspection jobs.</summary>
public sealed class SqlRelationalJobResultStore : IRelationalJobResultStore
{
    private const string Claim = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Runner
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Pending';";

    private const string Complete = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, ObjectCount = @Objects, ColumnCount = @Columns, Truncated = @Truncated, ProposalJson = @Proposal
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Running';";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlRelationalJobResultStore(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>One conditional UPDATE; one row affected means this caller holds the claim.</remarks>
    public async Task<bool> TryClaimAsync(RelationalJobTarget target, string runnerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerId);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Claim;
        AddIds(command, target);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Runner", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 100, Value = runnerId.Length > 100 ? runnerId[..100] : runnerId });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A proposal makes the job Completed; any other outcome makes it Failed with its code and no proposal.
    /// 2. One conditional UPDATE guarded by Status = Running and the job's own tenant, connection and revision.
    /// </remarks>
    public async Task<bool> CompleteAsync(RelationalJobTarget target, DiscoveryOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(outcome);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Complete;
        AddIds(command, target);
        var ok = outcome.IsOk;
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 20, Value = ok ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 40, Value = outcome.OutcomeCode.Length > 40 ? outcome.OutcomeCode[..40] : outcome.OutcomeCode });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Objects", SqlDbType = System.Data.SqlDbType.Int, Value = ok ? outcome.ObjectCount : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Columns", SqlDbType = System.Data.SqlDbType.Int, Value = ok ? outcome.ColumnCount : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Truncated", SqlDbType = System.Data.SqlDbType.Bit, Value = ok ? outcome.Proposal!.Truncated : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Proposal", SqlDbType = System.Data.SqlDbType.NVarChar, Size = -1, Value = ok ? outcome.Proposal!.ManifestJson : DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>Adds the four job ids as typed parameters.</summary>
    private static void AddIds(SqlCommand command, RelationalJobTarget target)
    {
        command.Parameters.Add(new SqlParameter { ParameterName = "@J", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = target.JobId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@T", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = target.TenantId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@C", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = target.ConnectionId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@R", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = target.RevisionId });
    }
}
