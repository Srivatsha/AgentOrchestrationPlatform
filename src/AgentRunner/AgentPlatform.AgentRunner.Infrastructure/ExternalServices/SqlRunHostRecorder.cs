// File: SqlRunHostRecorder.cs
// The real IRunHostRecorder: one parameterized INSERT into execution.RunExecutionHosts, guarded by NOT EXISTS on (RunId, Sequence) so a
// replayed or retried activity writes nothing twice. Values are bound as parameters; the identity strings are names only.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;

using Microsoft.Data.SqlClient;

/// <summary><see cref="IRunHostRecorder"/> over <c>execution.RunExecutionHosts</c>.</summary>
public sealed class SqlRunHostRecorder : IRunHostRecorder
{
    private readonly string _connectionString;

    /// <summary>Creates the recorder.</summary>
    /// <param name="connectionString">Connection to the database holding <c>execution.RunExecutionHosts</c>.</param>
    public SqlRunHostRecorder(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Insert the row only WHERE no row exists for (RunId, Sequence); a concurrent duplicate that still hits the primary key (2627) is the same "already recorded".
    /// 2. Report whether a row was inserted.
    /// </remarks>
    public async Task<bool> RecordAsync(Guid tenantId, Guid runId, int sequence, string reason, string? waitKind, RunnerIdentity host, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO execution.RunExecutionHosts (RunId, Sequence, TenantId, RunnerId, MachineName, RunAsAccount, Reason, WaitKind)
SELECT @RunId, @Sequence, @TenantId, @RunnerId, @MachineName, @RunAs, @Reason, @WaitKind
WHERE NOT EXISTS (SELECT 1 FROM execution.RunExecutionHosts WHERE RunId = @RunId AND Sequence = @Sequence);";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@Sequence", sequence);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@RunnerId", host.RunnerId);
        command.Parameters.AddWithValue("@MachineName", Cap(host.MachineName, 256));
        command.Parameters.AddWithValue("@RunAs", Cap(host.RunAsAccount, 512));
        command.Parameters.AddWithValue("@Reason", reason);
        command.Parameters.AddWithValue("@WaitKind", (object?)waitKind ?? DBNull.Value);
        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            return false;
        }
    }

    /// <summary>Caps a value to a column length.</summary>
    /// <param name="value">The value.</param>
    /// <param name="max">The column length.</param>
    /// <returns>The value, shortened when longer than <paramref name="max"/>.</returns>
    private static string Cap(string value, int max) => value.Length <= max ? value : value[..max];
}
