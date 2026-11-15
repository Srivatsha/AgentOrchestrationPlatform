// File: ThrowawayConnector.cs
// A throwaway connector in the shared connector catalog, for tests that must change an operation's availability without ever
// touching a shared row (the HttpApi 'request' row, or any seeded Planned row). It has a unique connector type, Source
// 'Builtin' (so no seeded-row query and no registration looks at it), two Available operations ("fetch", "fetch2") and one
// Planned operation ("later"), and removes everything on dispose. Flipping "fetch" to Planned leaves "fetch2" Available, so the
// operation-level code OPERATION_NOT_AVAILABLE applies; flipping both gives the connector-wide CONNECTOR_NOT_AVAILABLE.
// Each test owns its own instance, so flips never reach another test or another test project.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Data.SqlClient;

/// <summary>A uniquely named catalog connector with Available and Planned operations; see the file header.</summary>
public sealed class ThrowawayConnector : IAsyncDisposable
{
    private ThrowawayConnector(string type) => Type = type;

    /// <summary>The unique connector type key.</summary>
    public string Type { get; }

    /// <summary>Creates the connector row and its three operations.</summary>
    /// <returns>The connector; dispose it to remove its rows.</returns>
    public static async Task<ThrowawayConnector> CreateAsync()
    {
        var connector = new ThrowawayConnector("Throwaway" + Guid.NewGuid().ToString("N")[..12]);
        await connector.ExecAsync(
            @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
              VALUES (NEWID(), @T, N'Throwaway test connector', N'1.0.0', N'Test', N'Builtin');
              INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
              VALUES (@T, N'fetch', N'Fetch', N'Test', N'An available operation.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Available', N'Builtin'),
                     (@T, N'fetch2', N'Fetch 2', N'Test', N'A second available operation.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Available', N'Builtin'),
                     (@T, N'later', N'Later', N'Test', N'A planned operation.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Planned', N'Builtin');");
        return connector;
    }

    /// <summary>Sets the catalog status of one of this connector's operations.</summary>
    /// <param name="operationKey">The operation key.</param>
    /// <param name="status">Available or Planned.</param>
    public Task SetStatusAsync(string operationKey, string status) =>
        ExecAsync("UPDATE connectors.ConnectorOperations SET Status = @S WHERE ConnectorType = @T AND OperationKey = @K;", ("@S", status), ("@K", operationKey));

    /// <summary>
    /// Removes the connector's Draft tool versions, then its operations and its registry row. A Published tool version can never be
    /// deleted (trigger TR_ToolVersions_PublishedNotDeletable) and its foreign key keeps the catalog rows alive, so when a test
    /// published a tool on this connector the cleanup stops at that constraint (error 547) and the uniquely named connector stays,
    /// harmlessly (every seeded-row query of the other tests names the seeded connector types).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await ExecAsync(
                @"DELETE FROM agents.ToolVersions WHERE ConnectorType = @T AND Status <> 'Published';
                  DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T;
                  DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;");
        }
        catch (SqlException ex) when (ex.Number == 547)
        {
            // A Published tool version pins this connector for good; leave the throwaway rows (see the summary).
        }
    }

    /// <summary>Runs a statement with the connector type as @T and the given parameters.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Extra named parameters.</param>
    private async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@T", Type);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
