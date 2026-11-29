// File: ConnectorAvailabilityFlipRunTests.cs
// The whole run stage when a connector operation changes AFTER a tool and an agent were published and promoted: the REAL
// AgentInvokeNodeExecutor, the REAL PinnedAgentLoader over the REAL SQL catalog reader, the REAL Harness, the REAL
// PinnedToolBinding, the scripted fake LLM provider (no network, no Credential Broker) and the REAL Workflow Registry
// promotion kit. The only doubles are the recording connector registry and session provider, used to prove the refused tool
// call reached neither. The connector is a ThrowawayConnector (unique type, own operations), so no shared catalog row changes.
// Flow: publish a tool (null credential scope) on the throwaway "fetch" operation while it is Available, publish an agent that
// pins it, promote a workflow that pins the agent (the gate passes), flip the catalog row to Planned, run the agent node with a
// scripted model that calls the tool, and assert the recorded call is refused with the catalog's code (OPERATION_NOT_AVAILABLE
// while the connector still has another Available operation, CONNECTOR_NOT_AVAILABLE once it has none), the node ends Succeeded
// (the model is told the call was refused and answers), and the recording connector, registry and session saw nothing.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>An operation flipped to Planned after promotion is refused when the agent runs; see the file header.</summary>
public sealed class ConnectorAvailabilityFlipRunTests
{
    private const string ToolName = "flip_run_tool";

    /// <summary>Runs the agent node once with a scripted model that calls the tool, and returns the node result.</summary>
    private static async Task<NodeResult> RunAsync(AgentInvokeNodeExecutor executor, World world, Guid agentId, Guid agentVersionId)
    {
        var runId = await SeedRunAsync(world.TenantId);
        var task = "Go.\nFAKE_TOOL_CALL: " + JsonSerializer.Serialize(new { name = ToolName, arguments = new { } });
        return await executor.ExecuteAsync(Context(runId, world.TenantId, agentId, agentVersionId, task), CancellationToken.None);
    }

    /// <summary>Asserts the node ended Succeeded with exactly one refused tool call carrying the code, and nothing reached a connector.</summary>
    private static void AssertRefused(NodeResult result, string code, RecordingConnectorRegistry registry, RecordingSessionProvider sessions)
    {
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.Equal(1, output.GetProperty("refusedToolCalls").GetInt32());
        var call = output.GetProperty("toolCalls")[0];
        Assert.Equal("refused", call.GetProperty("outcome").GetString());
        Assert.Contains(code, call.GetProperty("result").GetString());
        Assert.Empty(registry.Created);
        Assert.Empty(sessions.Opens);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>A tool published and promoted while Available is refused at run time once flipped, with the operation code and then the connector code.</summary>
    [Fact]
    public async Task ToolPublishedAndPromotedWhileAvailable_IsRefusedAtRunAfterTheFlip_AndNothingExecutes()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        var world = await CreateWorldAsync();
        var (_, toolVersion) = await CreateConnectorToolAsync(world, connector.Type, "fetch", ToolName);
        var (agentId, agentVersion) = await CreateAgentAsync(world, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        await using (var kit = new RegistryPromotionKit(world.TenantId, world.Held))
        {
            var (workflowId, versionId) = await kit.SaveAgentWorkflowAsync(world.Author.UserId, agentId, agentVersion, "task");
            Assert.Empty((await kit.GetCheckAsync(workflowId, versionId)).Issues);
            await kit.PromoteAsync(versionId, world.Approver.UserId); // the gate passes while the operation is Available
        }

        var registry = new RecordingConnectorRegistry();
        var sessions = new RecordingSessionProvider();
        await using var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(registry);
                services.AddSingleton<ISessionProvider>(sessions);
            });
        var executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

        await connector.SetStatusAsync("fetch", "Planned");
        AssertRefused(await RunAsync(executor, world, agentId, agentVersion), "OPERATION_NOT_AVAILABLE", registry, sessions);

        await connector.SetStatusAsync("fetch2", "Planned");
        AssertRefused(await RunAsync(executor, world, agentId, agentVersion), "CONNECTOR_NOT_AVAILABLE", registry, sessions);
    }
}
