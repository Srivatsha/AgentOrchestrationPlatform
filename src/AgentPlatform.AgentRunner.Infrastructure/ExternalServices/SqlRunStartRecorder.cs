// File: SqlRunStartRecorder.cs
// The real IRunStartRecorder: one parameterized UPDATE, in the same narrow plain-ADO style as
// RegistryWorkflowGraphSource. It only ever moves a row forward from a not-yet-started status, so
// it cannot overwrite a terminal status the Gateway already reconciled, and repeating it is harmless.

using AgentPlatform.AgentRunner.Application.Interfaces;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary><see cref="IRunStartRecorder"/> over <c>execution.RunHistory</c>.</summary>
public sealed class SqlRunStartRecorder : IRunStartRecorder
{
    /// <summary>Connection to the database holding <c>execution.RunHistory</c>.</summary>
    private readonly string _connectionString;

    /// <summary>Creates the recorder.</summary>
    /// <param name="connectionString">Connection to the database holding <c>execution.RunHistory</c>.</param>
    public SqlRunStartRecorder(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task MarkRunningAsync(string orchestrationInstanceId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(orchestrationInstanceId, out var runId))
        {
            return;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE execution.RunHistory SET Status = 'Running', StartedAt = COALESCE(StartedAt, SYSUTCDATETIME()) " +
            "WHERE RunId = @RunId AND Status IN ('Queued', 'Dispatched');";
        command.Parameters.AddWithValue("@RunId", runId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
