// File: SqlRunStatusRecorder.cs
// The real IRunStatusRecorder: parameterized ADO over execution.RunHistory, in the same narrow
// style as RegistryWorkflowGraphSource. The terminal guard lives in the SQL itself (the WHERE
// clause), not in C#, because the Runner and the Gateway's read path both write this table and
// either can arrive late: a final status must never be written back to an unfinished one by
// whichever writer happens to lose the race.
//
// Parallel branches (fork / for-each) share one row, so the recorder is last-writer-wins among
// unfinished statuses, with one protection: the retry-path writes (Retrying, and the Running write
// that opens attempt 2 or later) pass yieldToPaused and never overwrite a Paused row, enforced in the
// WHERE clause. KNOWN LIMITATION (for spec reconciliation): with several concurrent waits, the first
// resume writes Running while another branch still waits, so the row shows Running until that branch
// pauses again or the run ends; and a Retrying write over a Running row still hides nothing worse than
// a branch that really is running. A per-branch status model would be needed to be exact.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary><see cref="IRunStatusRecorder"/> over <c>execution.RunHistory</c> and <c>execution.RunOutputs</c>.</summary>
public sealed class SqlRunStatusRecorder : IRunStatusRecorder
{
    /// <summary>Connection to the database holding <c>execution.RunHistory</c>.</summary>
    private readonly string _connectionString;

    /// <summary>Creates the recorder.</summary>
    /// <param name="connectionString">Connection to the database holding <c>execution.RunHistory</c>.</param>
    public SqlRunStatusRecorder(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Ignore an id that is not a GUID (a sub-workflow instance has a generated, non-run id).
    /// 2. Run one statement batch in its own transaction: UPDATE the row to the new status, only
    ///    WHERE the current status is not Completed, Failed or Cancelled and is not already the
    ///    new status, and (when yieldToPaused, the retry path) is not Paused. StartedAt is filled in if it was never set; CompletedAt is set only by a
    ///    final status and never overwritten.
    /// 3. For a final status that changed the row, insert the run output unless one is already
    ///    recorded (the first output wins), so a status can never commit without its output.
    /// 4. Report whether the UPDATE changed a row.
    /// </remarks>
    public async Task<bool> RecordAsync(string orchestrationInstanceId, RecordedRunStatus status, string? outputPayloadJson, CancellationToken cancellationToken, bool yieldToPaused = false)
    {
        if (!Guid.TryParse(orchestrationInstanceId, out var runId))
        {
            return false;
        }

        var isFinal = status is RecordedRunStatus.Completed or RecordedRunStatus.Failed or RecordedRunStatus.Cancelled;

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
            "UPDATE execution.RunHistory SET Status = @Status, " +
            "StartedAt = COALESCE(StartedAt, SYSUTCDATETIME()), " +
            "CompletedAt = CASE WHEN @IsFinal = 1 THEN COALESCE(CompletedAt, SYSUTCDATETIME()) ELSE CompletedAt END " +
            "WHERE RunId = @RunId AND Status NOT IN ('Completed', 'Failed', 'Cancelled') AND Status <> @Status " +
            "AND NOT (@YieldToPaused = 1 AND Status = 'Paused'); " +
            "DECLARE @Changed INT = @@ROWCOUNT; " +
            "IF @Changed = 1 AND @IsFinal = 1 AND @Output IS NOT NULL " +
            "INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson) " +
            "SELECT @RunId, @Output WHERE NOT EXISTS (SELECT 1 FROM execution.RunOutputs WITH (UPDLOCK, HOLDLOCK) WHERE RunId = @RunId); " +
            "COMMIT TRANSACTION; SELECT @Changed;";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@Status", status.ToString());
        command.Parameters.AddWithValue("@YieldToPaused", yieldToPaused ? 1 : 0);
        command.Parameters.AddWithValue("@IsFinal", isFinal ? 1 : 0);
        command.Parameters.AddWithValue("@Output", (object?)outputPayloadJson ?? DBNull.Value);

        var changed = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(changed) == 1;
    }
}
