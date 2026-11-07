// File: SqlRunStatusRepairStore.cs
// The SQL halves of the run-status repair: listing non-final rows across tenants and writing a final
// status. Plain parameterized ADO (no EF, so no tenant filter or change tracker is involved): the
// repair is an operator tool that must see every tenant's stuck rows. The write carries the same
// terminal guard in its WHERE clause as the Runner's recorder and EfWorkflowRunRepository.UpdateStatusAsync.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary><see cref="IStuckRunSource"/> and <see cref="IRunStatusRepairWriter"/> over <c>execution.RunHistory</c>.</summary>
public sealed class SqlRunStatusRepairStore : IStuckRunSource, IRunStatusRepairWriter
{
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">Connection to the database holding <c>execution.RunHistory</c>.</param>
    public SqlRunStatusRepairStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StuckRun>> ListNonFinalAsync(int max, StuckRun? after = null, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT TOP (@Max) RunId, TenantId, Status, StartedAt FROM execution.RunHistory " +
            "WHERE Status NOT IN ('Completed', 'Failed', 'Cancelled') " +
            "AND (@HasAfter = 0 OR COALESCE(StartedAt, '0001-01-01') > @AfterKey " +
            "OR (COALESCE(StartedAt, '0001-01-01') = @AfterKey AND RunId > @AfterRunId)) " +
            "ORDER BY COALESCE(StartedAt, '0001-01-01'), RunId;";
        command.Parameters.AddWithValue("@Max", Math.Clamp(max, 1, 100_000));
        command.Parameters.AddWithValue("@HasAfter", after is null ? 0 : 1);
        command.Parameters.Add("@AfterKey", System.Data.SqlDbType.DateTime2).Value = after?.StartedAt ?? new DateTime(1, 1, 1);
        command.Parameters.Add("@AfterRunId", System.Data.SqlDbType.UniqueIdentifier).Value = after?.RunId.Value ?? Guid.Empty;

        var rows = new List<StuckRun>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new StuckRun(new RunId(reader.GetGuid(0)), new TenantId(reader.GetGuid(1)), Enum.Parse<RunStatus>(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetDateTime(3)));
        }

        return rows;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. In one transaction, UPDATE the row to the final status WHERE it is still not final; CompletedAt
    ///    takes the engine's completion time (never overwritten once set), and StartedAt, if the row
    ///    never recorded one, takes the engine's creation time.
    /// 2. If the row changed and there is an output, insert it unless one is already recorded.
    /// </remarks>
    public async Task<bool> ApplyFinalAsync(StuckRun run, EngineRunObservation observation, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
            "UPDATE execution.RunHistory SET Status = @Status, " +
            "StartedAt = COALESCE(StartedAt, @CreatedAt, SYSUTCDATETIME()), " +
            "CompletedAt = COALESCE(CompletedAt, @CompletedAt, SYSUTCDATETIME()) " +
            "WHERE RunId = @RunId AND TenantId = @TenantId AND @Status IN ('Completed', 'Failed', 'Cancelled') AND Status NOT IN ('Completed', 'Failed', 'Cancelled'); " +
            "DECLARE @Changed INT = @@ROWCOUNT; " +
            "IF @Changed = 1 AND @Output IS NOT NULL " +
            "INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson) " +
            "SELECT @RunId, @Output WHERE NOT EXISTS (SELECT 1 FROM execution.RunOutputs WITH (UPDLOCK, HOLDLOCK) WHERE RunId = @RunId); " +
            "COMMIT TRANSACTION; SELECT @Changed;";
        command.Parameters.AddWithValue("@RunId", run.RunId.Value);
        command.Parameters.AddWithValue("@TenantId", run.TenantId.Value);
        command.Parameters.AddWithValue("@Status", observation.Status.ToString());
        command.Parameters.AddWithValue("@CreatedAt", (object?)observation.CreatedAtUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("@CompletedAt", (object?)observation.CompletedAtUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("@Output", (object?)observation.OutputPayloadJson ?? DBNull.Value);

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
    }
}
