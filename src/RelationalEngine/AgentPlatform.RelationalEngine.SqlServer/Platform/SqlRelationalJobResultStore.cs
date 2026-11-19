// File: SqlRelationalJobResultStore.cs
// SQL implementation of IRelationalJobResultStore over connectors.RelationalIntrospectionJobs (threat model R42, R44, E5; connection-wizard.md 5.6.2, control W40). Every write is a CONDITIONAL
// UPDATE (no read-then-write): the claim moves Pending to Running, the completion moves Running to Completed or Failed, each filtered by the job's own tenant, connection and revision, so a double
// claim, a double completion or a foreign job id changes nothing and reports false. ClaimNextAsync is the Runner's poll: ONE short transaction that picks the oldest Pending job with
// UPDLOCK, READPAST (two Runners never wait on, or take, the same row) and then runs the same conditional update; no external call is made while the lock is held. It writes codes, counts, warning
// codes, the elapsed time and the metadata-only proposal text; it never writes a value read from a data row (introspection reads none, R43). It lives in the SqlServer adapter project because that
// is the only engine project allowed to reference the SQL driver. The platform restrictions (0052, 0055) let the Runner update a job but never create or delete one.

using System.Data;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Claims and completes Relational jobs.</summary>
public sealed class SqlRelationalJobResultStore : IRelationalJobResultStore
{
    private const string Claim = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Runner
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Pending';";

    private const string PickNext = @"
SELECT TOP (1) JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind
FROM connectors.RelationalIntrospectionJobs WITH (UPDLOCK, READPAST, ROWLOCK)
WHERE Status = N'Pending'
ORDER BY RequestedAt;";

    private const string Complete = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, ObjectCount = @Objects, ColumnCount = @Columns, Truncated = @Truncated, ProposalJson = @Proposal
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Running' AND JobKind = N'Introspection';";

    private const string CompleteTest = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, WarningCodes = @Warnings, ElapsedMs = @Elapsed
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Running' AND JobKind = N'Test';";

    private const string Expire = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = N'Expired', CompletedAt = SYSUTCDATETIME()
WHERE Status IN (N'Pending', N'Running') AND RequestedAt < @Cutoff;";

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
        AddRunner(command, runnerId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Begin a short transaction; pick the oldest Pending job with UPDLOCK, READPAST (a row another Runner is claiming is skipped, not waited on).
    /// 2. Run the same conditional UPDATE as TryClaimAsync on the picked row and commit; nothing else happens inside the transaction.
    /// 3. Return the ids and kind, or null when nothing was pending (or the update lost, which cannot happen under the lock).
    /// </remarks>
    public async Task<RelationalJobTarget?> ClaimNextAsync(string runnerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerId);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        RelationalJobTarget? picked = null;
        await using (var pick = connection.CreateCommand())
        {
            pick.Transaction = transaction;
            pick.CommandText = PickNext;
            await using var reader = await pick.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                picked = new RelationalJobTarget(reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(0), reader.GetGuid(4), reader.GetString(5));
            }
        }

        if (picked is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = Claim;
            AddIds(update, picked);
            AddRunner(update, runnerId);
            var claimed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return claimed ? picked : null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A proposal makes the job Completed; any other outcome makes it Failed with its code and no proposal.
    /// 2. One conditional UPDATE guarded by Status = Running, the Introspection kind and the job's own tenant, connection and revision.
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
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = SqlDbType.NVarChar, Size = 20, Value = ok ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = SqlDbType.NVarChar, Size = 40, Value = Cut(outcome.OutcomeCode, 40) });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Objects", SqlDbType = SqlDbType.Int, Value = ok ? outcome.ObjectCount : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Columns", SqlDbType = SqlDbType.Int, Value = ok ? outcome.ColumnCount : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Truncated", SqlDbType = SqlDbType.Bit, Value = ok ? outcome.Proposal!.Truncated : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Proposal", SqlDbType = SqlDbType.NVarChar, Size = -1, Value = ok ? outcome.Proposal!.ManifestJson : DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>One conditional UPDATE guarded by Status = Running, the Test kind and the job's own ids; OK is Completed, any other code is Failed; warning codes are a comma list of fixed engine codes.</remarks>
    public async Task<bool> CompleteTestAsync(RelationalJobTarget target, ConnectionTestResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(result);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CompleteTest;
        AddIds(command, target);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = SqlDbType.NVarChar, Size = 20, Value = result.IsOk ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = SqlDbType.NVarChar, Size = 40, Value = Cut(result.ResultCode, 40) });
        var warnings = result.WarningCodes.Count == 0 ? null : Cut(string.Join(',', result.WarningCodes), 200);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Warnings", SqlDbType = SqlDbType.NVarChar, Size = 200, Value = (object?)warnings ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Elapsed", SqlDbType = SqlDbType.Int, Value = (int)Math.Min(result.ElapsedMs, int.MaxValue) });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>One UPDATE of every Pending or Running job requested before the cut-off; returns the row count.</remarks>
    public async Task<int> ExpireStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Expire;
        command.Parameters.Add(new SqlParameter { ParameterName = "@Cutoff", SqlDbType = SqlDbType.DateTime2, Value = DateTime.UtcNow - olderThan });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cuts text to a maximum length.</summary>
    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

    /// <summary>Adds the Runner instance id parameter.</summary>
    private static void AddRunner(SqlCommand command, string runnerId) =>
        command.Parameters.Add(new SqlParameter { ParameterName = "@Runner", SqlDbType = SqlDbType.NVarChar, Size = 100, Value = Cut(runnerId, 100) });

    /// <summary>Adds the four job ids as typed parameters.</summary>
    private static void AddIds(SqlCommand command, RelationalJobTarget target)
    {
        command.Parameters.Add(new SqlParameter { ParameterName = "@J", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.JobId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@T", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.TenantId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@C", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.ConnectionId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@R", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.RevisionId });
    }
}
