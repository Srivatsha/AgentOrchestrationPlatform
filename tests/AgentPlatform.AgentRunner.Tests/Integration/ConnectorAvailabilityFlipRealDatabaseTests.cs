// File: ConnectorAvailabilityFlipRealDatabaseTests.cs
// Availability is checked at run time, not only at publish: with the REAL SQL tool reader and the REAL PinnedToolBinding, a tool
// published while HttpApi 'request' is Available is refused once the catalog row is flipped to Planned (HttpApi then has no Available
// operation at all, so the code is CONNECTOR_NOT_AVAILABLE), and runs again when the row is restored to Available.
// The test changes a shared catalog row, so it runs in its own non-parallel collection and restores the row in a finally block.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Collection that runs without any other collection in parallel, for tests that change a shared catalog row.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedCatalogRowCollection
{
    /// <summary>Name used by [Collection].</summary>
    public const string Name = "SharedCatalogRow";
}

/// <summary>Run-time availability of a published tool when its catalog operation changes; see the file header.</summary>
[Collection(SharedCatalogRowCollection.Name)]
public sealed class ConnectorAvailabilityFlipRealDatabaseTests
{
    private const string Config = "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}";

    private const string EmptySchema = "{\"type\":\"object\",\"properties\":{}}";

    private const string SetStatusSql = "UPDATE connectors.ConnectorOperations SET Status = @S WHERE ConnectorType = N'HttpApi' AND OperationKey = N'request';";

    /// <summary>Sets the HttpApi request operation's catalog status.</summary>
    /// <param name="status">Available or Planned.</param>
    private static async Task SetStatusAsync(string status)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = new SqlCommand(SetStatusSql, connection);
        command.Parameters.AddWithValue("@S", status);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Runs the tool through a binding built over a fresh read of its definition from SQL, as a run does.</summary>
    /// <param name="world">The test tenant.</param>
    /// <param name="versionId">The published tool version.</param>
    /// <param name="registry">Receives the registry double.</param>
    /// <returns>The invocation result.</returns>
    private static async Task<ToolInvocationResult> RunAsync(World world, Guid versionId, RecordingConnectorRegistry registry)
    {
        var definition = (await world.Author.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single();
        var binding = new PinnedToolBinding(new[] { new PinnedTool(definition) }, "node-1", registry, new RecordingSessionProvider(), NullLogger.Instance);
        return await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "flip_zen", "{}"), CancellationToken.None);
    }

    /// <summary>A published HttpApi tool is refused when its operation is flipped to Planned, and runs again when it is restored to Available.</summary>
    [Fact]
    public async Task PublishedTool_IsRefusedWhenItsOperationBecomesPlanned_AndRunsAgainWhenRestored()
    {
        var world = await CreateWorldAsync();
        var (_, versionId) = await CreateToolAsync(world, "flip_zen", Config, EmptySchema, scope: "invoke");
        var original = await ScalarAsync("SELECT Status FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'request';");
        Assert.Equal("Available", original);
        try
        {
            var before = new RecordingConnectorRegistry();
            Assert.True((await RunAsync(world, versionId, before)).Succeeded);
            Assert.Single(before.Connector.Invocations);

            await SetStatusAsync("Planned");
            var refusedRegistry = new RecordingConnectorRegistry();
            var refused = await RunAsync(world, versionId, refusedRegistry);

            Assert.False(refused.Succeeded);
            Assert.Equal(ToolInvocationErrorKind.Refused, refused.ErrorKind);
            Assert.True(refused.ResultJson.Contains("CONNECTOR_NOT_AVAILABLE") || refused.ResultJson.Contains("OPERATION_NOT_AVAILABLE"), refused.ResultJson);
            Assert.Empty(refusedRegistry.Created);
            Assert.Empty(refusedRegistry.Connector.Invocations);

            await SetStatusAsync("Available");
            var after = new RecordingConnectorRegistry();
            Assert.True((await RunAsync(world, versionId, after)).Succeeded);
            Assert.Single(after.Connector.Invocations);
        }
        finally
        {
            await SetStatusAsync("Available");
        }
    }

    /// <summary>Reads one scalar as text.</summary>
    /// <param name="sql">The query.</param>
    private static async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = new SqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }
}
