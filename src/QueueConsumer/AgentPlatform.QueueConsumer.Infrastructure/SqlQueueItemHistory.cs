// File: SqlQueueItemHistory.cs
// The SQL side of the item attempts history (build-queue-dispatch): SqlQueueRunFactsReader (a narrow, read-only look at a run's version and approvals) and SqlQueueItemHistoryStore (the only
// writer of queues.QueueItems.AttemptsData). Raw parameterised SQL. Tenancy: the system-level consumer has no ambient tenant, so every statement names the tenant explicitly and reaches the row
// through its tenant-filtered parent (execution.RunHistory.TenantId for a run, queues.WorkQueues.TenantId for an item); a foreign id finds nothing. Nothing here logs or returns a payload.

namespace AgentPlatform.QueueConsumer.Infrastructure;

using System.Data;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueueConsumer.Application;

/// <summary>Reads the version and approval facts of a finished run.</summary>
public sealed class SqlQueueRunFactsReader : IQueueRunFactsReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlQueueRunFactsReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select the run by id AND tenant (no row means a missing or foreign run).
    /// 2. Count the run's approval tasks and sum their waiting seconds (created to resolved; an unresolved task counts until the run's completion, or now).
    /// </remarks>
    public async Task<QueueRunFacts?> ReadAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT r.WorkflowVersionId, r.CompletedAt,
       (SELECT COUNT(*) FROM hitl.ApprovalTasks a WHERE a.RunId = r.RunId),
       (SELECT ISNULL(SUM(CASE WHEN a.ResolvedAt IS NOT NULL THEN DATEDIFF_BIG(SECOND, a.CreatedAt, a.ResolvedAt)
                               ELSE DATEDIFF_BIG(SECOND, a.CreatedAt, COALESCE(r.CompletedAt, SYSUTCDATETIME())) END), 0)
        FROM hitl.ApprovalTasks a WHERE a.RunId = r.RunId)
FROM execution.RunHistory r
WHERE r.RunId = @RunId AND r.TenantId = @TenantId;";
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@RunId", SqlDbType.UniqueIdentifier).Value = runId;
        command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = tenantId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new QueueRunFacts(
            reader.GetGuid(0),
            reader.IsDBNull(1) ? null : DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc),
            reader.GetInt32(2),
            Math.Max(0, reader.GetInt64(3)));
    }
}

/// <summary>Reads and writes the AttemptsData of an item.</summary>
public sealed class SqlQueueItemHistoryStore : IQueueItemHistoryStore
{
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlQueueItemHistoryStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. In one transaction, select the item's AttemptsData and CreatedAt with an update lock, reaching the item through its queue's tenant (a foreign item finds no row: false).
    /// 2. Let the caller compute the new text from the current one and write it with an UPDATE keyed on the item id only (the trigger on InputMetadata is not involved: that column is untouched).
    /// 3. Commit. The CHECK on the column refuses invalid JSON or text over 16384 characters; QueueAttemptsDocument keeps within that, so a refusal here is a defect and surfaces as an exception.
    /// </remarks>
    public async Task<bool> UpdateAsync(Guid tenantId, Guid itemId, Func<string?, DateTime, string> update, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);

        string? current;
        DateTime createdAt;
        await using (var select = new SqlCommand(
            "SELECT i.AttemptsData, i.CreatedAt FROM queues.QueueItems i WITH (UPDLOCK, ROWLOCK) JOIN queues.WorkQueues q ON q.QueueId = i.QueueId AND q.TenantId = @TenantId WHERE i.ItemId = @ItemId;",
            connection, transaction))
        {
            select.Parameters.Add("@ItemId", SqlDbType.UniqueIdentifier).Value = itemId;
            select.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = tenantId;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            current = reader.IsDBNull(0) ? null : reader.GetString(0);
            createdAt = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
        }

        var next = update(current, createdAt);
        await using (var write = new SqlCommand("UPDATE queues.QueueItems SET AttemptsData = @Data WHERE ItemId = @ItemId;", connection, transaction))
        {
            write.Parameters.Add("@Data", SqlDbType.NVarChar, -1).Value = next;
            write.Parameters.Add("@ItemId", SqlDbType.UniqueIdentifier).Value = itemId;
            await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
