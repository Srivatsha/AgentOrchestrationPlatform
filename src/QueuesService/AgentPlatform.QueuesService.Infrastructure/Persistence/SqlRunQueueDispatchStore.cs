// File: SqlRunQueueDispatchStore.cs
// The concrete IRunQueueDispatchStore and the ONLY writer of run-added queue items (build-queue-dispatch, threat note QD-C07, C08, C10, C11, C16; amendments QD-A03, A04, A05).
// Raw parameterised SQL, not IQueueWriter.AddItemAsync: that method returns the EXISTING item's id on a Reference clash, which for a run's step would hand one run another run's item.
//
// An add is ONE transaction:
//   1. sp_getapplock (Exclusive, owner Transaction) on "queue-add-run:<runId>" and then "queue-add-queue:<queueId>" (fixed order, so two callers cannot deadlock). With both held,
//      the caps below are exact under parallel calls: the 500th item of a run and the 10,000th waiting item of a queue are decided one at a time (among run adds: the Console and
//      email intake do not take these locks).
//   2. Look up (queue, run, node key) FIRST: found with the same canonical content, reference and batch id is a replay (duplicate true, nothing written); found but different is
//      QUEUE_KEY_REUSED (fail closed, row unchanged). A replay is only ever found within the same run (no cross-run oracle) and is never refused by a cap.
//   3. Caps: items already added by the run (counted in the table, over all queues), waiting items of the queue (New + InProgress).
//   4. Dispatch depth: the depth of the item that started the run, read through queues.QueueItemRuns (no item, or NULL, is 0); a run started for an item of the SAME queue may not add
//      to it (QUEUE_SELF_FEED); the new item is caller depth + 1, refused above the configured maximum.
//   5. Insert. A unique violation here is a Reference held by another row (the node key clash was excluded by step 2 under the locks): QUEUE_REFERENCE_EXISTS, with no item id.
//   6. Call beforeCommit (the required Granted audit record); if it throws, roll back. Otherwise commit.
// The tenant is part of the queue check (queues.WorkQueues.TenantId) as defence in depth: the caller has already scoped the run and queue. Nothing here logs content, a reference or a
// batch id; a failure is logged as its exception type only.

using System.Data;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

using AgentPlatform.QueuesService.Application.Dispatch;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

/// <summary>SQL-backed <see cref="IRunQueueDispatchStore"/>.</summary>
public sealed class SqlRunQueueDispatchStore : IRunQueueDispatchStore
{
    private const byte NewStatusId = 1;
    private const byte InProgressStatusId = 2;
    private static readonly int[] UniqueViolations = { 2627, 2601 };

    private readonly string _connectionString;
    private readonly ILogger<SqlRunQueueDispatchStore> _logger;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="logger">Logs a failure as its exception type only.</param>
    public SqlRunQueueDispatchStore(string connectionString, ILogger<SqlRunQueueDispatchStore> logger)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Open a connection and a transaction; take the run lock then the queue lock (10 s timeout; a timeout is Unavailable).
    /// 2. Confirm the queue belongs to the tenant; look up the replay by (queue, run, node key) and decide duplicate or key reuse.
    /// 3. Check the per-run count and the queue backlog, then the dispatch depth and the self-feed rule.
    /// 4. Insert; a unique violation is a Reference clash with another row (re-checking the replay first).
    /// 5. Write the required audit record through the callback and commit; a failure there rolls everything back.
    /// </remarks>
    public async Task<StoreAddResult> AddAsync(StoreAddCommand command, Func<Guid, CancellationToken, Task> beforeCommit, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);

            if (!await TakeLockAsync(connection, transaction, $"queue-add-run:{command.RunId:N}", cancellationToken).ConfigureAwait(false)
                || !await TakeLockAsync(connection, transaction, $"queue-add-queue:{command.QueueId:N}", cancellationToken).ConfigureAwait(false))
            {
                return new StoreAddResult(QueueDispatchCodes.Unavailable, null, false);
            }

            if (await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM queues.WorkQueues WHERE QueueId = @Q AND TenantId = @T;", cancellationToken, ("@Q", command.QueueId), ("@T", command.TenantId)).ConfigureAwait(false) == 0)
            {
                return new StoreAddResult(QueueDispatchCodes.QueueNotFound, null, false);
            }

            var existing = await FindOwnAsync(connection, transaction, command, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return Same(existing, command)
                    ? new StoreAddResult(null, existing.ItemId, true)
                    : new StoreAddResult(QueueDispatchCodes.KeyReused, null, false);
            }

            if (await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM queues.QueueItems WHERE AddedByRunId = @R;", cancellationToken, ("@R", command.RunId)).ConfigureAwait(false) >= command.MaxItemsPerRun)
            {
                return new StoreAddResult(QueueDispatchCodes.RunLimit, null, false);
            }

            if (await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q AND StatusId IN (@New, @InProgress);", cancellationToken,
                    ("@Q", command.QueueId), ("@New", NewStatusId), ("@InProgress", InProgressStatusId)).ConfigureAwait(false) >= command.MaxBacklog)
            {
                return new StoreAddResult(QueueDispatchCodes.BacklogFull, null, false);
            }

            var (callerQueue, callerDepth) = await ReadCallerAsync(connection, transaction, command.RunId, cancellationToken).ConfigureAwait(false);
            if (callerQueue == command.QueueId)
            {
                return new StoreAddResult(QueueDispatchCodes.SelfFeed, null, false);
            }

            var newDepth = callerDepth + 1;
            if (newDepth > command.MaxDispatchDepth)
            {
                return new StoreAddResult(QueueDispatchCodes.DispatchDepth, null, false);
            }

            var itemId = Guid.NewGuid();
            try
            {
                await InsertAsync(connection, transaction, command, itemId, newDepth, cancellationToken).ConfigureAwait(false);
            }
            catch (SqlException ex) when (UniqueViolations.Contains(ex.Number))
            {
                var again = await FindOwnAsync(connection, transaction, command, cancellationToken).ConfigureAwait(false);
                if (again is not null)
                {
                    return Same(again, command) ? new StoreAddResult(null, again.ItemId, true) : new StoreAddResult(QueueDispatchCodes.KeyReused, null, false);
                }

                return new StoreAddResult(QueueDispatchCodes.ReferenceExists, null, false);
            }

            await beforeCommit(itemId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new StoreAddResult(null, itemId, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("A run queue item add failed and was rolled back ({FailureType}).", ex.GetType().Name);
            return new StoreAddResult(QueueDispatchCodes.Unavailable, null, false);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. One SELECT, tenant-checked through the queue's own row, with the optional filters as parameters (never concatenated text).
    /// 2. Oldest first with the item id as tie-breaker, at most Take rows; content is selected only when asked for.
    /// 3. No UPDATE, no claim, no lock hint: reading never changes an item.
    /// </remarks>
    public async Task<IReadOnlyList<StoredQueueItemRow>> ReadAsync(StoreReadQuery query, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT TOP (@Take) i.ItemId, i.Reference, i.BatchId, i.StatusId, i.RetryCount, i.CreatedAt, i.StartedAt, i.EndedAt, i.ExceptionMessage, i.OutputData,
       CASE WHEN @IncludeContent = 1 THEN i.SpecificContent ELSE N'' END
FROM queues.QueueItems i
JOIN queues.WorkQueues q ON q.QueueId = i.QueueId AND q.TenantId = @TenantId
WHERE i.QueueId = @QueueId
  AND (@StatusId IS NULL OR i.StatusId = @StatusId)
  AND (@BatchId IS NULL OR i.BatchId = @BatchId)
  AND (@From IS NULL OR i.CreatedAt >= @From)
  AND (@To IS NULL OR i.CreatedAt < @To)
ORDER BY i.CreatedAt, i.ItemId;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@Take", SqlDbType.Int).Value = query.Take;
        command.Parameters.Add("@IncludeContent", SqlDbType.Bit).Value = query.IncludeContent;
        command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = query.TenantId;
        command.Parameters.Add("@QueueId", SqlDbType.UniqueIdentifier).Value = query.QueueId;
        command.Parameters.Add("@StatusId", SqlDbType.TinyInt).Value = query.StatusId is { } status ? status : DBNull.Value;
        command.Parameters.Add("@BatchId", SqlDbType.NVarChar, 100).Value = (object?)query.BatchId ?? DBNull.Value;
        command.Parameters.Add("@From", SqlDbType.DateTime2).Value = query.CreatedFrom is { } from ? from : DBNull.Value;
        command.Parameters.Add("@To", SqlDbType.DateTime2).Value = query.CreatedTo is { } to ? to : DBNull.Value;

        var rows = new List<StoredQueueItemRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new StoredQueueItemRow(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetByte(3),
                reader.GetInt32(4),
                reader.GetDateTime(5),
                reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                reader.IsDBNull(7) ? null : reader.GetDateTime(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10)));
        }

        return rows;
    }

    /// <summary>The replay candidate: the item this run already added at this node key to this queue.</summary>
    private sealed record OwnRow(Guid ItemId, string Content, string? Reference, string? BatchId);

    /// <summary>Takes one transaction-owned application lock; false when it could not be taken in time.</summary>
    private static async Task<bool> TakeLockAsync(SqlConnection connection, SqlTransaction transaction, string resource, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("DECLARE @r INT; EXEC @r = sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000; SELECT @r;", connection, transaction);
        command.Parameters.Add("@Resource", SqlDbType.NVarChar, 255).Value = resource;
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) >= 0;
    }

    /// <summary>Runs a scalar count query inside the transaction.</summary>
    private static async Task<int> ScalarAsync(SqlConnection connection, SqlTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Finds the item this run already added at this node key (within the same queue only).</summary>
    private static async Task<OwnRow?> FindOwnAsync(SqlConnection connection, SqlTransaction transaction, StoreAddCommand command, CancellationToken cancellationToken)
    {
        await using var select = new SqlCommand(
            "SELECT ItemId, SpecificContent, Reference, BatchId FROM queues.QueueItems WHERE QueueId = @Q AND AddedByRunId = @R AND AddedByNodeKey = @K;", connection, transaction);
        select.Parameters.Add("@Q", SqlDbType.UniqueIdentifier).Value = command.QueueId;
        select.Parameters.Add("@R", SqlDbType.UniqueIdentifier).Value = command.RunId;
        select.Parameters.Add("@K", SqlDbType.NVarChar, 300).Value = command.NodeKey;
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new OwnRow(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    /// <summary>True when the existing row has exactly the content, reference and batch id of the command (compared as canonical text).</summary>
    private static bool Same(OwnRow existing, StoreAddCommand command) =>
        string.Equals(existing.Content, command.CanonicalContent, StringComparison.Ordinal)
        && string.Equals(existing.Reference, command.Reference, StringComparison.Ordinal)
        && string.Equals(existing.BatchId, command.BatchId, StringComparison.Ordinal);

    /// <summary>Reads the queue and dispatch depth of the item whose claim started this run (none: no queue, depth 0).</summary>
    private static async Task<(Guid? Queue, int Depth)> ReadCallerAsync(SqlConnection connection, SqlTransaction transaction, Guid runId, CancellationToken cancellationToken)
    {
        await using var select = new SqlCommand(
            "SELECT TOP (1) i.QueueId, i.DispatchDepth FROM queues.QueueItemRuns l JOIN queues.QueueItems i ON i.ItemId = l.ItemId WHERE l.RunId = @R;", connection, transaction);
        select.Parameters.Add("@R", SqlDbType.UniqueIdentifier).Value = runId;
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (null, 0);
        }

        return (reader.GetGuid(0), reader.IsDBNull(1) ? 0 : reader.GetByte(1));
    }

    /// <summary>Inserts the new item with its provenance columns.</summary>
    private static async Task InsertAsync(SqlConnection connection, SqlTransaction transaction, StoreAddCommand command, Guid itemId, int depth, CancellationToken cancellationToken)
    {
        await using var insert = new SqlCommand(@"
INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt, BatchId, AddedByRunId, AddedByNodeKey, DispatchDepth)
VALUES (@Id, @Q, @New, 0, @Content, @Ref, 0, @Now, @Batch, @R, @K, @Depth);", connection, transaction);
        insert.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = itemId;
        insert.Parameters.Add("@Q", SqlDbType.UniqueIdentifier).Value = command.QueueId;
        insert.Parameters.Add("@New", SqlDbType.TinyInt).Value = NewStatusId;
        insert.Parameters.Add("@Content", SqlDbType.NVarChar, -1).Value = command.CanonicalContent;
        insert.Parameters.Add("@Ref", SqlDbType.NVarChar, 400).Value = (object?)command.Reference ?? DBNull.Value;
        insert.Parameters.Add("@Now", SqlDbType.DateTime2).Value = command.NowUtc;
        insert.Parameters.Add("@Batch", SqlDbType.NVarChar, 100).Value = (object?)command.BatchId ?? DBNull.Value;
        insert.Parameters.Add("@R", SqlDbType.UniqueIdentifier).Value = command.RunId;
        insert.Parameters.Add("@K", SqlDbType.NVarChar, 300).Value = command.NodeKey;
        insert.Parameters.Add("@Depth", SqlDbType.TinyInt).Value = (byte)depth;
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
