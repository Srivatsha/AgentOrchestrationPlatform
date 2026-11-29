// File: ConnectorAvailabilityFlipRealDatabaseTests.cs
// Availability is checked at run time, not only at publish: with the REAL SQL tool reader and the REAL PinnedToolBinding, a tool
// published while its catalog operation is Available is refused once the catalog row is flipped to Planned, and the refusal code
// follows the catalog data: OPERATION_NOT_AVAILABLE while the connector still has another Available operation, and
// CONNECTOR_NOT_AVAILABLE once it has none. When the rows are restored the availability refusal is gone.
// These tests never touch a shared catalog row: the flips happen on a ThrowawayConnector (unique type name, own operations,
// removed in a finally), so they can run beside any other test or test project. The shared HttpApi 'request' row stays
// Available throughout, and an unflipped HttpApi tool is run while the throwaway connector is flipped to prove it is unaffected.
// A throwaway connector has no runtime mapping, so once it is Available again the binding's NEXT check (unsupported_connector)
// answers; the assertions say exactly that rather than pretending the tool executes.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Run-time availability of a published tool when its catalog operation changes; see the file header.</summary>
public sealed class ConnectorAvailabilityFlipRealDatabaseTests
{
    private const string Config = "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}";

    private const string EmptySchema = "{\"type\":\"object\",\"properties\":{}}";

    /// <summary>Runs the tool through a binding built over a fresh read of its definition from SQL, as a run does.</summary>
    /// <param name="world">The test tenant.</param>
    /// <param name="versionId">The published tool version.</param>
    /// <param name="toolName">The tool name the model calls.</param>
    /// <param name="registry">The registry double the binding uses.</param>
    /// <returns>The invocation result.</returns>
    private static async Task<ToolInvocationResult> RunAsync(World world, Guid versionId, string toolName, RecordingConnectorRegistry registry)
    {
        var definition = (await world.Author.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single();
        var binding = new PinnedToolBinding(new[] { new PinnedTool(definition) }, "node-1", registry, new RecordingSessionProvider(), NullLogger.Instance);
        return await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", toolName, "{}"), CancellationToken.None);
    }

    /// <summary>Asserts a refusal with the given code that never reached the connector registry or a connector.</summary>
    private static async Task AssertRefusedAsync(World world, Guid versionId, string toolName, string code)
    {
        var registry = new RecordingConnectorRegistry();
        var result = await RunAsync(world, versionId, toolName, registry);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains(code, result.ResultJson);
        Assert.Empty(registry.Created);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>A published tool on a throwaway connector is refused with the operation code, then the connector code, and the availability refusal is gone once restored.</summary>
    [Fact]
    public async Task PublishedTool_IsRefusedWhenItsOperationBecomesPlanned_AndTheRefusalIsGoneWhenRestored()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        var world = await CreateWorldAsync();
        var (_, versionId) = await CreateConnectorToolAsync(world, connector.Type, "fetch", "flip_tool");

        await AssertRefusedAsync(world, versionId, "flip_tool", "unsupported_connector"); // Available: only the mapping check answers

        await connector.SetStatusAsync("fetch", "Planned");
        await AssertRefusedAsync(world, versionId, "flip_tool", "OPERATION_NOT_AVAILABLE"); // fetch2 is still Available

        await connector.SetStatusAsync("fetch2", "Planned");
        await AssertRefusedAsync(world, versionId, "flip_tool", "CONNECTOR_NOT_AVAILABLE"); // no Available operation left

        await connector.SetStatusAsync("fetch", "Available");
        await connector.SetStatusAsync("fetch2", "Available");
        await AssertRefusedAsync(world, versionId, "flip_tool", "unsupported_connector"); // restored: availability no longer refuses
        var restored = (await world.Author.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single();
        Assert.Null(restored.AvailabilityRefusalCode);
    }

    /// <summary>A published HttpApi tool keeps running while a different connector's operations are flipped: the shared HttpApi row is never needed to change.</summary>
    [Fact]
    public async Task UnflippedHttpApiTool_StillRuns_WhileAThrowawayConnectorIsFlipped()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        var world = await CreateWorldAsync();
        var (_, httpVersion) = await CreateToolAsync(world, "stable_zen", Config, EmptySchema, scope: "invoke");
        var (_, flippedVersion) = await CreateConnectorToolAsync(world, connector.Type, "fetch", "flipped_tool");
        await connector.SetStatusAsync("fetch", "Planned");
        await connector.SetStatusAsync("fetch2", "Planned");

        await AssertRefusedAsync(world, flippedVersion, "flipped_tool", "CONNECTOR_NOT_AVAILABLE");
        var registry = new RecordingConnectorRegistry();
        var result = await RunAsync(world, httpVersion, "stable_zen", registry);

        Assert.True(result.Succeeded);
        Assert.Single(registry.Connector.Invocations);
    }
}
