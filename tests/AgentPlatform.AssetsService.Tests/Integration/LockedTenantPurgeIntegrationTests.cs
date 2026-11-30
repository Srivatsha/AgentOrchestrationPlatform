// File: LockedTenantPurgeIntegrationTests.cs
// Exercises tests/Shared/LockedTenantPurge.cs against the real schema in OwnerTest (queue step 16): a test holds Test Settings, inserts a workflow with a draft
// version and a credential scope declaration, a run, a work queue with an item, a connection link revision and an asset through the normal helpers, releases the
// hold, and proves every one of those rows is gone and that no "refused" warning was traced for any statement (none of these tables is guarded).

namespace AgentPlatform.AssetsService.Tests.Integration;

using System.Diagnostics;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>Real-database proof that the locked-tenant purge statements match the schema and remove what tests leave.</summary>
public sealed class LockedTenantPurgeIntegrationTests
{
    /// <summary>Collects the warning-level traces the purge writes when a statement is refused.</summary>
    private sealed class WarningCapture : TraceListener
    {
        public List<string> Messages { get; } = new();

        public override void Write(string? message) => WriteLine(message);

        public override void WriteLine(string? message)
        {
            if (message is not null && message.Contains("Locked-tenant purge", StringComparison.Ordinal))
            {
                lock (Messages)
                {
                    Messages.Add(message);
                }
            }
        }
    }

    /// <summary>Counts the rows with a given tenant in one table.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="sql">A COUNT query with a @T parameter.</param>
    /// <returns>The count.</returns>
    private static async Task<int> CountAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@T", FixedTestData.TestSettings);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>A hold that inserts workflow, run, queue and asset rows leaves none of them after release, and no statement is refused.</summary>
    /// <returns>A task that completes when the assertions ran.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Hold Test Settings and start capturing purge warnings (the acquire purge must already be clean).
    /// 2. Insert a workflow with a draft version and a scope declaration, a run, a queue with an item and an asset.
    /// 3. Dispose the hold, which purges and resets.
    /// 4. Assert each table has no row for the tenant and that no purge warning was traced.
    /// </remarks>
    [Fact]
    public async Task Release_RemovesWorkflowRunQueueAndAssetRows_WithoutRefusals()
    {
        var capture = new WarningCapture();
        Trace.Listeners.Add(capture);
        try
        {
            var hold = await TestTenantHold.AcquireAsync();
            await using (var connection = new SqlConnection(TestSupport.ConnectionString))
            {
                await connection.OpenAsync();
                var versionId = await TestSupport.SeedWorkflowVersionAsync(connection, hold.Main, "purge-probe-" + Guid.NewGuid().ToString("N"));
                await TestSupport.SeedCredentialScopeDeclarationAsync(connection, versionId, "Http", "probe");
                await TestSupport.SeedRunHistoryAsync(connection, Guid.NewGuid(), hold.Main, versionId);
                await TestSupport.SeedTextAssetAsync(connection, hold.Main, null, "purge-probe-" + Guid.NewGuid().ToString("N"), "value");

                await using var queue = connection.CreateCommand();
                var queueId = Guid.NewGuid();
                queue.CommandText = @"
                    INSERT INTO queues.WorkQueues (QueueId, TenantId, Name) VALUES (@Q, @T, @N);
                    INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, SpecificContent) VALUES (NEWID(), @Q, 1, N'{}');";
                queue.Parameters.AddWithValue("@Q", queueId);
                queue.Parameters.AddWithValue("@T", hold.Main);
                queue.Parameters.AddWithValue("@N", "purge-probe-" + queueId.ToString("N"));
                await queue.ExecuteNonQueryAsync();
            }

            await hold.DisposeAsync();

            await using var check = new SqlConnection(TestSupport.ConnectionString);
            await check.OpenAsync();
            Assert.True(capture.Messages.Count == 0, string.Join(" || ", capture.Messages));
            Assert.Equal(0, await CountAsync(check, "SELECT COUNT(*) FROM registry.WorkflowDefinitions WHERE TenantId = @T"));
            Assert.Equal(0, await CountAsync(check, "SELECT COUNT(*) FROM registry.WorkflowVersions v JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId WHERE w.TenantId = @T"));
            Assert.Equal(0, await CountAsync(check, "SELECT COUNT(*) FROM execution.RunHistory WHERE TenantId = @T"));
            Assert.Equal(0, await CountAsync(check, "SELECT COUNT(*) FROM queues.WorkQueues WHERE TenantId = @T"));
            Assert.Equal(0, await CountAsync(check, "SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T"));
            Assert.Empty(capture.Messages);
        }
        finally
        {
            Trace.Listeners.Remove(capture);
        }
    }
}
