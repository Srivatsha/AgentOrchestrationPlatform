// File: AgentInvokeGoldenPathTests.cs
// End-to-end proof for agent.invoke with nothing standing in for the behaviour under test:
//   * the real Agent Catalog (tool and agent created by one user, published by another: maker-checker),
//   * the real Workflow Registry gate and promotion (the agent pin is validated, the tool's credential
//     scope is derived and declared in registry.CredentialScopeDeclarations),
//   * the real orchestration on a SQL-backed Durable Task store (the executor runs as a DTF activity),
//   * the real Harness and LLM Gateway with the scripted fake provider emitting a real tool call,
//   * the real Credential Broker (a separate process) checking out the DECLARED scope, and the real
//     HttpApiConnector calling a real public HTTP target (api.github.com/zen). The Toolkit's SSRF policy
//     rejects loopback addresses unconditionally, so a local stub listener cannot be a target (see
//     ToolkitActionNodeExecutorRealIntegrationTests); the public host matches that precedent.
// The replay test (a run in flight resumes after a newer agent version is published and still uses the
// pinned one) uses the recording connector/session doubles, because what it proves is WHICH version ran,
// not the network path.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Golden path and replay for the agent.invoke node.</summary>
[Collection(CredentialBrokerCollection.Name)]
public sealed class AgentInvokeGoldenPathTests
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(120);

    private readonly CredentialBrokerProcessFixture _broker;

    /// <summary>Creates the test class with the collection-shared real Credential Broker process.</summary>
    /// <param name="broker">The broker fixture.</param>
    public AgentInvokeGoldenPathTests(CredentialBrokerProcessFixture broker) => _broker = broker;

    /// <summary>A runner executor that forwards to a replaceable inner executor, to model a host restart (a fresh composition with no in-memory state).</summary>
    private sealed class SwappableExecutor : INodeExecutor
    {
        /// <summary>The executor currently receiving calls; replaced to model a host restart.</summary>
        public INodeExecutor? Inner { get; set; }

        /// <summary>Handles only agent.invoke nodes.</summary>
        /// <param name="nodeType">The node type.</param>
        /// <returns>True for agent.invoke.</returns>
        public bool CanHandle(string nodeType) => nodeType == "agent.invoke";

        /// <summary>Forwards to the current inner executor.</summary>
        /// <param name="context">The node context.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The inner executor's result.</returns>
        public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken) =>
            Inner!.ExecuteAsync(context, cancellationToken);
    }

    /// <summary>A node that blocks until released, so a run can be held in flight.</summary>
    private sealed class HoldExecutor : INodeExecutor
    {
        /// <summary>Completed when the node has started.</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Complete this to let the node finish.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Handles only test.hold nodes.</summary>
        /// <param name="nodeType">The node type.</param>
        /// <returns>True for test.hold.</returns>
        public bool CanHandle(string nodeType) => nodeType == "test.hold";

        /// <summary>Signals entry, waits for release, then succeeds.</summary>
        /// <param name="context">The node context.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A succeeded result.</returns>
        public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            // 180 s (build-test-stability): the test publishes a second agent version before releasing; on a loaded shared database that took longer than 60 s and the held node failed.
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(180), cancellationToken).ConfigureAwait(false);
            return NodeResult.Succeeded(context.NodeId, "{\"held\":true}", "released");
        }
    }

    /// <summary>
    /// Golden path: create tool and agent, publish with two users, pin in a workflow, promote through the real gate, run for real with a real tool call through the real Toolkit path.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Author creates tool (credential scope invoke) and agent; the approver publishes both.
    /// 2. Author saves a workflow pinning that exact agent version; the Promote panel's check lists HttpApi/invoke; the approver promotes.
    /// 3. The scope is declared in registry.CredentialScopeDeclarations by the promotion.
    /// 4. Run on the real DTF host with the real executor, real broker and the real HttpApiConnector.
    /// 5. Assert the run succeeded, the tool call was made for real (HTTP 200) and recorded without the URL.
    /// </remarks>
    [Fact]
    public async Task GoldenPath_PublishPinPromoteRun_RealToolCallThroughRealToolkit()
    {
        // The Broker authorizes the "invoke" scope only when no other connection of the tenant approves it for another destination, which Test Main's rigs do: this runs in Test Isolation, under its lock.
        await using var isolation = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        var world = await CreateLockedWorldAsync(isolation);
        var zen = world.ToolName("github_zen");
        var (_, toolVersion) = await CreateToolAsync(
            world, "github_zen", "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}", "{\"type\":\"object\",\"properties\":{}}");
        var (agentId, versionId) = await CreateAgentAsync(world, "You answer using the " + zen + " tool.", null, 5, 8000, new[] { toolVersion });

        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, workflowVersionId) = await registry.SaveAgentWorkflowAsync(
            world.Author.UserId, agentId, versionId, "Give me one line of zen.\nFAKE_TOOL_CALL: {\"name\":\"" + zen + "\",\"arguments\":{}}");
        var check = await registry.GetCheckAsync(workflowId, workflowVersionId);
        Assert.Empty(check.Issues);
        Assert.Contains(check.CredentialScopes, s => s.TargetType == "HttpApi" && s.ScopeName == "invoke");

        await registry.PromoteAsync(workflowVersionId, world.Approver.UserId);
        Assert.Equal(new[] { "HttpApi/invoke" }, await registry.DeclaredScopesAsync(workflowVersionId));

        var runId = Guid.NewGuid();
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, workflowVersionId);
        }

        await using var provider = BuildProvider(BuildConfiguration(_broker.BaseAddress));
        var executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { executor });

        var outcome = await host.RunAsync(runId, workflowVersionId, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var history = await host.GetHistoryJsonAsync(runId);
        Assert.Contains(zen, history);
        Assert.Contains("succeeded", history);
        Assert.Contains("statusCode", history);
        Assert.DoesNotContain("api.github.com/zen", history);

        var llm = provider.GetServices<AgentPlatform.LlmGateway.Application.Interfaces.ILlmProviderClient>().OfType<FakeLlmProviderClient>().Single();
        Assert.Equal(2, llm.ReceivedRequests.Count);
        Assert.All(llm.ReceivedRequests, r => Assert.Contains(zen, r.ToolSchemas!.Single()));
        Assert.Equal(2, (await LedgerForNodeAsync(runId, "agent1")).Rows);
    }

    /// <summary>
    /// Replay: a run in flight on pinned version N resumes after version N+1 is published and still uses N.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Publish agent version 1 (instructions V1, tool lookup_items); promote-equivalent seeded workflow: hold node, then the agent node pinned to version 1.
    /// 2. Start the run on the real DTF host with a first composition; the run blocks at the hold node.
    /// 3. Publish version 2 (instructions V2, a different tool).
    /// 4. Simulate a host restart: dispose the first composition and slot in a brand-new one, then release the hold; DTF replays the orchestration from history.
    /// 5. Assert the second composition's model received V1 instructions and the V1 tool set only, and its connector was asked for version 1's tool.
    /// </remarks>
    [Fact]
    public async Task Replay_RunInFlight_StillUsesPinnedVersionAfterNewerVersionPublished()
    {
        var world = await CreateWorldAsync();
        var (_, tool1) = await CreateToolAsync(world, "lookup_items", "{\"method\":\"GET\",\"url\":\"https://api.github.com/a\"}", QuerySchema);
        var (_, tool2) = await CreateToolAsync(world, "lookup_other", "{\"method\":\"GET\",\"url\":\"https://api.github.com/b\"}", QuerySchema);
        var (agentId, version1) = await CreateAgentAsync(world, "INSTRUCTIONS-V1", null, 5, 8000, new[] { tool1 });

        Guid workflowVersionId;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            (_, workflowVersionId) = await SeedWorkflowAsync(
                connection, world.TenantId, Guid.NewGuid(), "hold",
                new[]
                {
                    N("hold", "test.hold"),
                    N("agent1", "agent.invoke", ("AgentId", agentId.ToString()), ("AgentVersionId", version1.ToString()),
                        ("TaskInput", "Go.\nFAKE_TOOL_CALL: {\"name\":\"" + world.ToolName("lookup_items") + "\",\"arguments\":{\"q\":\"x\"}}")),
                    N("end", "terminal")
                },
                new[] { E("hold", "agent1"), E("agent1", "end") });
        }

        var runId = Guid.NewGuid();
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, workflowVersionId);
        }

        var configuration = BuildConfiguration("http://localhost:1");
        var firstRegistry = new RecordingConnectorRegistry();
        await using var first = BuildProvider(configuration, s =>
        {
            s.AddSingleton<IConnectorRegistry>(firstRegistry);
            s.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
        });
        var swappable = new SwappableExecutor { Inner = first.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single() };
        var hold = new HoldExecutor();
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { hold, swappable });

        await host.StartAsync(runId, workflowVersionId, "{}");
        await hold.Entered.Task.WaitAsync(LoadedMachine.Bound(TimeSpan.FromSeconds(60)));

        // A newer published version appears while the run is in flight.
        var version2 = await PublishNextVersionAsync(world, agentId, "INSTRUCTIONS-V2", new[] { tool2 });
        Assert.NotEqual(version1, version2);

        // "Host restart" here means a fresh DI composition (new executor, connector registry and session provider
        // with no in-memory state) swapped in behind the SwappableExecutor inside the SAME in-process DTF host.
        // It is not a process kill. Process-kill replay coverage (history replayed by a new host process) lives in
        // the existing WorkflowReplayTests; this test proves the executor itself depends on nothing but the pin.
        var secondRegistry = new RecordingConnectorRegistry();
        var secondSessions = new RecordingSessionProvider();
        await using var second = BuildProvider(configuration, s =>
        {
            s.AddSingleton<IConnectorRegistry>(secondRegistry);
            s.AddSingleton<ISessionProvider>(secondSessions);
        });
        swappable.Inner = second.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        hold.Release.TrySetResult();

        var outcome = await host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var llm = second.GetServices<AgentPlatform.LlmGateway.Application.Interfaces.ILlmProviderClient>().OfType<FakeLlmProviderClient>().Single();
        Assert.NotEmpty(llm.ReceivedRequests);
        Assert.All(llm.ReceivedRequests, r =>
        {
            var prompt = string.Join("\n", r.Messages.Select(m => m.Content));
            Assert.Contains("INSTRUCTIONS-V1", prompt);
            Assert.DoesNotContain("INSTRUCTIONS-V2", prompt);
            Assert.Contains(world.ToolName("lookup_items"), r.ToolSchemas!.Single());
            Assert.DoesNotContain(world.ToolName("lookup_other"), string.Join(" ", r.ToolSchemas!));
        });
        Assert.Equal(1, secondRegistry.Connector.Invocations.Count);
        Assert.Contains("/a", JsonDocument.Parse(secondRegistry.Connector.Invocations[0].ArgumentsJson).RootElement.GetProperty("url").GetString());
        Assert.Empty(firstRegistry.Created);
    }
}
