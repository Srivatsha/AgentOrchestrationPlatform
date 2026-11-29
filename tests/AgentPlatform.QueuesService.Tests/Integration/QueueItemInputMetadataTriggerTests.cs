// File: QueueItemInputMetadataTriggerTests.cs
// Database-level proof of the write-once trigger TR_QueueItems_InputMetadataImmutable (migration 0077, build-queue-dispatch, owner decision of 2026-11-29), on the shared test database.
// The trigger is applied to a database by the migration tool, not by these tests (tests never run DDL). While the connected database does not have the trigger yet, the tests are SKIPPED
// with a message saying so (checked once, at discovery, against sys.triggers); they run for real once 0077 is applied.
// Fixed tenant only (CLAUDE.md, owner 2026-11-28): the seeded Dev Tenant. Each test makes its own uniquely named queue and removes it with its items at the end.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>A fact that is skipped, with a clear message, when the connected database has no TR_QueueItems_InputMetadataImmutable trigger.</summary>
public sealed class TriggerRequiredFactAttribute : FactAttribute
{
    /// <summary>Checks sys.triggers once and sets <see cref="FactAttribute.Skip"/> when the trigger is absent or the database cannot be reached.</summary>
    /// <remarks>Steps: open the test database; count the trigger on queues.QueueItems; when none, skip with the migration number to apply.</remarks>
    public TriggerRequiredFactAttribute()
    {
        try
        {
            using var connection = new SqlConnection(TestSupport.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sys.triggers WHERE name = 'TR_QueueItems_InputMetadataImmutable' AND parent_id = OBJECT_ID('queues.QueueItems') AND is_disabled = 0;";
            if ((int)command.ExecuteScalar()! == 0)
            {
                Skip = "Skipped: TR_QueueItems_InputMetadataImmutable does not exist in the connected database; apply migration 0077_Queues_InputMetadataImmutableTrigger.sql to it, then run again.";
            }
        }
        catch (SqlException)
        {
            Skip = "Skipped: the test database could not be read to check for TR_QueueItems_InputMetadataImmutable.";
        }
    }
}

/// <summary>InputMetadata cannot change after insert, at the database level.</summary>
public sealed class QueueItemInputMetadataTriggerTests : IAsyncLifetime
{
    private static readonly Guid DevTenant = new("11111111-1111-1111-1111-111111111111");

    private readonly string _prefix = $"QIT-{Guid.NewGuid():N}"[..16];
    private readonly List<Guid> _queues = new();

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var queue in _queues)
        {
            await ExecAsync(connection, "DELETE FROM queues.QueueItems WHERE QueueId = @Q; DELETE FROM queues.WorkQueues WHERE QueueId = @Q;", ("@Q", queue));
        }
    }

    private static async Task<int> ExecAsync(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ReadMetadataAsync(SqlConnection connection, Guid item)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;";
        command.Parameters.AddWithValue("@I", item);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : (string)result;
    }

    private async Task<(SqlConnection Connection, Guid Item)> SeedAsync(string? metadata)
    {
        var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await TestSupport.SeedQueueAsync(connection, DevTenant, $"{_prefix} {Guid.NewGuid():N}");
        _queues.Add(queue);
        var item = await TestSupport.SeedQueueItemAsync(connection, queue);
        if (metadata is not null)
        {
            await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V WHERE ItemId = @I;", ("@V", metadata), ("@I", item));
        }

        return (connection, item);
    }

    /// <summary>Changing InputMetadata after it was set is refused with error 51076, and the stored text is unchanged.</summary>
    /// <remarks>Steps: seed an item whose InputMetadata is set; try to change it; expect SqlException with error 51076; read the column back unchanged.</remarks>
    [TriggerRequiredFact]
    public async Task ChangingInputMetadata_IsRefused_AtTheDatabase()
    {
        const string original = "{\"v\":1,\"source\":\"console\"}";
        var (connection, item) = await SeedAsync(original);
        await using (connection)
        {
            var refused = await Assert.ThrowsAsync<SqlException>(() =>
                ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V WHERE ItemId = @I;", ("@V", "{\"v\":1,\"source\":\"tampered\"}"), ("@I", item)));
            Assert.Contains(refused.Errors.Cast<SqlError>(), e => e.Number == 51076);
            Assert.Equal(original, await ReadMetadataAsync(connection, item));
        }
    }

    /// <summary>Clearing InputMetadata once set is refused too.</summary>
    /// <remarks>Steps: seed an item with InputMetadata; set it to NULL; expect error 51076; the text is still there.</remarks>
    [TriggerRequiredFact]
    public async Task ClearingInputMetadata_IsRefused_AtTheDatabase()
    {
        const string original = "{\"v\":1,\"source\":\"workflow\"}";
        var (connection, item) = await SeedAsync(original);
        await using (connection)
        {
            var refused = await Assert.ThrowsAsync<SqlException>(() =>
                ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = NULL WHERE ItemId = @I;", ("@I", item)));
            Assert.Contains(refused.Errors.Cast<SqlError>(), e => e.Number == 51076);
            Assert.Equal(original, await ReadMetadataAsync(connection, item));
        }
    }

    /// <summary>Setting InputMetadata from NULL, rewriting the same text and updating other columns stay allowed.</summary>
    /// <remarks>Steps: seed an item without InputMetadata; set it once; rewrite the identical text; update Priority; read back.</remarks>
    [TriggerRequiredFact]
    public async Task FirstWrite_SameText_AndOtherColumns_AreAllowed()
    {
        const string metadata = "{\"v\":1,\"source\":\"email\"}";
        var (connection, item) = await SeedAsync(null);
        await using (connection)
        {
            Assert.Equal(1, await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V WHERE ItemId = @I;", ("@V", metadata), ("@I", item)));
            Assert.Equal(1, await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V WHERE ItemId = @I;", ("@V", metadata), ("@I", item)));
            Assert.Equal(1, await ExecAsync(connection, "UPDATE queues.QueueItems SET Priority = 9 WHERE ItemId = @I;", ("@I", item)));
            Assert.Equal(metadata, await ReadMetadataAsync(connection, item));
        }
    }
}
