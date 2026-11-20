// File: SqlQueueRunLinkStore.cs
// The concrete IQueueRunLinkStore: raw parameterized SQL over queues.QueueItemRuns, joined to queues.QueueItems, queues.WorkQueues, registry.Triggers and the Runner-written
// execution.RunHistory / execution.RunOutputs. Raw SQL (not EF) for the same reasons as the claim: the reconcile is ONE set-based query across five tables, the reserve is
// one transaction with an update lock, and the whole component is a system-level reader (no ambient tenant) whose tenant comes from each item's own queue row.
//
// Every read joins the CURRENT CLAIM (item InProgress, ProcessedByConsumerId = the link's trigger, StartedAt = the link's ClaimedAt), so a link of an older claim or an item
// already reconciled drops out of every query by itself, which is what makes the reconcile safe to repeat. What this does and does not give under TWO lease holders (a lease
// hand-over): the READS are idempotent, but a worker that read a link just before losing the lease can still write afterwards. That late write cannot hit another worker's newer
// claim, because every item write the cycle makes (complete, fail, release) carries the link's ClaimedAt in its WHERE (IQueueConsumerOperations.*ClaimAsync) and is a logged no-op
// when the item has moved on. The one write here that is NOT claim-tied is FailUndispatchedRunAsync, which is keyed to the run id and guarded by status Queued/Dispatched.
//
// The one write outside the queues schema is FailUndispatchedRunAsync: a run that never reached the engine (a crash between the run row insert and the dispatch) has no
// Runner to record its end, so the consumer records it Failed, guarded by status Queued/Dispatched, exactly like the Runner's own guarded write. Fixed text only.
// Nothing here returns or logs an item payload.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using System.Data;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;

/// <summary>SQL-backed <see cref="IQueueRunLinkStore"/>.</summary>
public sealed class SqlQueueRunLinkStore : IQueueRunLinkStore
{
    private const byte InProgressStatusId = 2;
    private const string ClaimJoin = @"
JOIN queues.QueueItems i ON i.ItemId = l.ItemId AND i.StatusId = 2 AND i.ProcessedByConsumerId = l.TriggerId AND i.StartedAt = l.ClaimedAt
JOIN queues.WorkQueues q ON q.QueueId = i.QueueId
JOIN execution.RunHistory rh ON rh.RunId = l.RunId AND rh.TenantId = q.TenantId AND rh.TriggerId = l.TriggerId";

    private readonly string _connectionString;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string (queues, registry and execution live in one database).</param>
    /// <param name="timeProvider">Source of the current time for the link's StartedAt.</param>
    public SqlQueueRunLinkStore(string connectionString, TimeProvider timeProvider)
    {
        _connectionString = connectionString;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. In one transaction, confirm the item is still InProgress under this trigger with this claim time (taking an update lock on the item row).
    /// 2. Compute the next attempt as MAX(Attempt) + 1 for the item under a range lock and insert the link; PK (ItemId, Attempt) and UNIQUE (RunId) are the last line of defence.
    /// 3. Return the attempt, or 0 when the claim is no longer held (nothing is inserted).
    /// </remarks>
    public async Task<int> ReserveAttemptAsync(Guid itemId, Guid triggerId, DateTime claimedAtUtc, Guid runId, CancellationToken cancellationToken)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @Attempt INT = 0;
IF EXISTS (SELECT 1 FROM queues.QueueItems WITH (UPDLOCK, ROWLOCK)
           WHERE ItemId = @ItemId AND StatusId = @InProgressStatusId AND ProcessedByConsumerId = @TriggerId AND StartedAt = @ClaimedAt)
BEGIN
    SELECT @Attempt = ISNULL(MAX(Attempt), 0) + 1 FROM queues.QueueItemRuns WITH (UPDLOCK, HOLDLOCK) WHERE ItemId = @ItemId;
    INSERT INTO queues.QueueItemRuns (ItemId, Attempt, RunId, TriggerId, ClaimedAt, StartedAt)
    VALUES (@ItemId, @Attempt, @RunId, @TriggerId, @ClaimedAt, @Now);
END
COMMIT TRANSACTION;
SELECT @Attempt;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ItemId", itemId);
        command.Parameters.AddWithValue("@TriggerId", triggerId);
        command.Parameters.Add("@ClaimedAt", SqlDbType.DateTime2).Value = claimedAtUtc;
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.Add("@Now", SqlDbType.DateTime2).Value = _timeProvider.GetUtcNow().UtcDateTime;
        command.Parameters.AddWithValue("@InProgressStatusId", InProgressStatusId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Delete the link of this run id only when no execution.RunHistory row exists for it (a link of a started run is never deleted).
    /// </remarks>
    public async Task DiscardUnstartedAsync(Guid runId, CancellationToken cancellationToken)
    {
        const string sql = @"
DELETE l FROM queues.QueueItemRuns l
WHERE l.RunId = @RunId AND NOT EXISTS (SELECT 1 FROM execution.RunHistory r WHERE r.RunId = l.RunId);";
        await ExecuteAsync(sql, cancellationToken, ("@RunId", runId)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. One query: links joined to the current claim of an InProgress item, to its queue (tenant, project), to the trigger (workflow) and to the run row whose status is
    ///    Completed, Failed or Cancelled, with the recorded output and error columns left-joined.
    /// 2. Oldest completion first, at most max rows.
    /// </remarks>
    public async Task<IReadOnlyList<FinishedItemRun>> ListFinishedAsync(int max, CancellationToken cancellationToken)
    {
        var sql = $@"
SELECT TOP (@Max) l.ItemId, i.QueueId, q.TenantId, q.ProjectId, l.TriggerId, t.WorkflowId, l.Attempt, l.RunId, rh.Status,
       ro.OutputPayloadJson, ro.ErrorCategory, ro.ErrorDetail, l.ClaimedAt
FROM queues.QueueItemRuns l
{ClaimJoin}
JOIN registry.Triggers t ON t.TriggerId = l.TriggerId
LEFT JOIN execution.RunOutputs ro ON ro.RunId = l.RunId
WHERE rh.Status IN ('Completed', 'Failed', 'Cancelled')
ORDER BY rh.CompletedAt, l.StartedAt;";

        var rows = new List<FinishedItemRun>();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Max", max);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new FinishedItemRun(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.GetGuid(4),
                reader.GetGuid(5),
                reader.GetInt32(6),
                reader.GetGuid(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                DateTime.SpecifyKind(reader.GetDateTime(12), DateTimeKind.Utc)));
        }

        return rows;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Links of the current claim of an InProgress item whose run row is NOT terminal, started before the cut-off, and never checked or last checked before the re-check cut-off.
    /// 2. Oldest first, at most max rows.
    /// </remarks>
    public async Task<IReadOnlyList<ActiveItemRun>> ListActiveRunsToCheckAsync(DateTime startedBeforeUtc, DateTime notCheckedSinceUtc, int max, CancellationToken cancellationToken)
    {
        var sql = $@"
SELECT TOP (@Max) l.RunId, q.TenantId, rh.Status, l.StartedAt
FROM queues.QueueItemRuns l
{ClaimJoin}
WHERE rh.Status NOT IN ('Completed', 'Failed', 'Cancelled')
  AND l.StartedAt < @StartedBefore
  AND (l.LastReconciledAt IS NULL OR l.LastReconciledAt < @NotCheckedSince)
ORDER BY l.StartedAt;";

        var rows = new List<ActiveItemRun>();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Max", max);
        command.Parameters.Add("@StartedBefore", SqlDbType.DateTime2).Value = startedBeforeUtc;
        command.Parameters.Add("@NotCheckedSince", SqlDbType.DateTime2).Value = notCheckedSinceUtc;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new ActiveItemRun(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task MarkCheckedAsync(Guid runId, DateTime checkedAtUtc, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE queues.QueueItemRuns SET LastReconciledAt = @At WHERE RunId = @RunId;",
            cancellationToken,
            ("@RunId", runId),
            ("@At", checkedAtUtc)).ConfigureAwait(false);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. In one transaction, set the run row Failed (CompletedAt filled in) only WHERE its status is still Queued or Dispatched AND a link of the same trigger in the same tenant names it
    ///    (a run id is never failed on the id alone).
    /// 2. When that changed the row and no output exists, insert one carrying only the category and the fixed detail.
    /// 3. Return whether the row changed.
    /// </remarks>
    public async Task<bool> FailUndispatchedRunAsync(Guid runId, string errorCategory, string errorDetail, CancellationToken cancellationToken)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE rh SET Status = 'Failed', CompletedAt = COALESCE(rh.CompletedAt, SYSUTCDATETIME())
FROM execution.RunHistory rh
WHERE rh.RunId = @RunId AND rh.Status IN ('Queued', 'Dispatched')
  AND EXISTS (SELECT 1 FROM queues.QueueItemRuns l JOIN queues.QueueItems i ON i.ItemId = l.ItemId JOIN queues.WorkQueues q ON q.QueueId = i.QueueId
              WHERE l.RunId = rh.RunId AND l.TriggerId = rh.TriggerId AND q.TenantId = rh.TenantId);
DECLARE @Changed INT = @@ROWCOUNT;
IF @Changed = 1 AND NOT EXISTS (SELECT 1 FROM execution.RunOutputs WITH (UPDLOCK, HOLDLOCK) WHERE RunId = @RunId)
    INSERT INTO execution.RunOutputs (RunId, ErrorCategory, ErrorDetail) VALUES (@RunId, @Category, @Detail);
COMMIT TRANSACTION;
SELECT @Changed;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@Category", errorCategory);
        command.Parameters.AddWithValue("@Detail", errorDetail);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Look for a run row of this run id whose status is still Queued and that a link names (a read only).
    /// 2. True when it exists: the run holds a quota slot and nothing will dispatch it.
    /// </remarks>
    public async Task<bool> IsRunStillQueuedAsync(Guid runId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT CASE WHEN EXISTS (SELECT 1 FROM execution.RunHistory rh JOIN queues.QueueItemRuns l ON l.RunId = rh.RunId
                         WHERE rh.RunId = @RunId AND rh.Status = 'Queued') THEN 1 ELSE 0 END;";
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
    }

    /// <summary>Runs one parameterized non-query statement.</summary>
    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.CommandType = CommandType.Text;
        foreach (var (name, value) in parameters)
        {
            if (value is DateTime moment) { command.Parameters.Add(name, SqlDbType.DateTime2).Value = moment; } else { command.Parameters.AddWithValue(name, value); }
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
