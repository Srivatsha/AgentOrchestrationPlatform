// File: ToolPlatformFaultNodeTests.cs
// Revision cycle 2 of build-browser-connection-wizard (owner run b44ffd9a): a browser that cannot be started for platform reasons (BROWSER_LOW_MEMORY above all) must fail the agent
// step and the run, not be handed to the model (which submitted needs_review and let the run end Completed). The REAL AgentInvokeNodeExecutor, Agent Catalog and node execution policy
// are used over SQL Server with a stub Harness that reports HarnessOutcome.ToolPlatformFault (the Harness loop itself is proven in AgentHarness.Tests, the tool mapping in BrowserDispatchTests):
//   * the node FAILS with the Transient category (so the node's retry policy retries it), a plain message naming the code and the low memory, the failed tool call (with its code) in the
//     step output, and a Harness outcome that is not a submitted needs_review result;
//   * with node MaxAttempts 3 the REAL DTF policy attempts it three times (each attempt is a fresh agent run and so a fresh browser) and then routes to the OnFailure handler;
//   * with no retries and no handler the run ends with the node failed.
// Needs the SQL Server test database (AGENTPLATFORM_TEST_DATABASE=AgentPlatformOwnerTest).
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Collections.Concurrent;
using System.Text.Json;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.Entities;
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
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>A tool platform fault fails the agent.invoke node (retryable) and the run.</summary>
public sealed class ToolPlatformFaultNodeTests
{
    private const string LowMemoryJson = "{\"error\":\"BROWSER_LOW_MEMORY\",\"category\":\"PlatformFault\",\"message\":\"The Runner does not have enough free memory to start a browser. Free memory on the Runner or retry later.\"}";

    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    /// <summary>A stub harness that reports one failed open_browser call and a platform fault.</summary>
    private sealed class FaultingHarness : IAgentHarness
    {
        /// <summary>How many times the harness was run (one per node attempt).</summary>
        public int Runs;

        /// <inheritdoc/>
        public Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Runs);
            var records = new List<HarnessToolCallRecord> { new(1, "c1", "open_browser", "{}", false, false, LowMemoryJson) };
            return Task.FromResult(new HarnessResult(HarnessOutcome.ToolPlatformFault, null, new AgentContext(request.RunId, request.NodeId, request.TenantId), 1, records, LowMemoryJson));
        }
    }

    /// <summary>Wraps a real executor and records the attempt number of every call and its result.</summary>
    private sealed class RecordingExecutor : INodeExecutor
    {
        private readonly INodeExecutor _inner;

        /// <summary>The attempt numbers seen.</summary>
        public ConcurrentQueue<int> Attempts { get; } = new();

        /// <summary>The results returned.</summary>
        public ConcurrentQueue<NodeResult> Results { get; } = new();

        /// <summary>Creates the wrapper.</summary>
        /// <param name="inner">The real executor.</param>
        public RecordingExecutor(INodeExecutor inner) => _inner = inner;

        /// <inheritdoc/>
        public bool CanHandle(string nodeType) => _inner.CanHandle(nodeType);

        /// <inheritdoc/>
        public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
        {
            Attempts.Enqueue(context.Attempt);
            var result = await _inner.ExecuteAsync(context, cancellationToken).ConfigureAwait(false);
            Results.Enqueue(result);
            return result;
        }
    }

    /// <summary>Builds the real composition with the faulting harness in place of the real one.</summary>
    private static async Task<(World World, ServiceProvider Provider, AgentInvokeNodeExecutor Executor, FaultingHarness Harness, Guid AgentId, Guid VersionId)> BuildAsync()
    {
        var world = await CreateWorldAsync();
        var harness = new FaultingHarness();
        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(new RecordingConnectorRegistry());
                services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
                services.AddSingleton<IAgentHarness>(harness);
            });
        var executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        var (agentId, versionId) = await CreateAgentAsync(world, "You are a helper.", null, 4, 8000, Array.Empty<Guid>());
        return (world, provider, executor, harness, agentId, versionId);
    }

    /// <summary>The node fails with the Transient (retryable) category and a plain message; the failed call and its code are in the step output; it is not a submitted result.</summary>
    [Fact]
    public async Task PlatformFault_FailsTheNode_Retryable_WithAPlainMessage_AndTheCallRecorded()
    {
        var (world, provider, executor, harness, agentId, versionId) = await BuildAsync();
        await using var providerScope = provider;
        var runId = await SeedRunAsync(world.TenantId);

        var result = await executor.ExecuteAsync(Context(runId, world.TenantId, agentId, versionId, "Open the portal."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
        Assert.Equal("The browser could not be started: the Runner is low on memory (BROWSER_LOW_MEMORY). The step failed; retry it later or free memory on the Runner.", result.ErrorMessage);
        Assert.Equal(1, harness.Runs);
        var call = JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("toolCalls").EnumerateArray().Single();
        Assert.Equal("open_browser", call.GetProperty("toolName").GetString());
        Assert.Equal("failed", call.GetProperty("outcome").GetString());
        Assert.Contains("BROWSER_LOW_MEMORY", result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("needs_review", result.OutputPayloadJson, StringComparison.Ordinal);
    }

    /// <summary>The message of any other platform fault code is plain and names the code; an unreadable error still gives a generic plain message.</summary>
    [Theory]
    [InlineData("{\"error\":\"BROWSER_LAUNCH_FAILED\",\"message\":\"The browser could not be started.\"}", "The browser could not be started (BROWSER_LAUNCH_FAILED).")]
    [InlineData("{\"error\":\"BROWSER_SESSION_LOST\",\"message\":\"The browser session is not available. Open a new browser session; the earlier one is lost.\"}", "(BROWSER_SESSION_LOST)")]
    [InlineData("not json", "(UNKNOWN)")]
    public void PlatformFaultMessage_IsPlain(string json, string expectedPart)
    {
        var message = AgentInvokeNodeExecutor.PlatformFaultMessage(json);

        Assert.Contains(expectedPart, message, StringComparison.Ordinal);
        Assert.Contains("The browser could not be", message, StringComparison.Ordinal);
    }

    /// <summary>With node MaxAttempts 3 the real policy attempts the faulting node three times (a fresh agent run, so a fresh browser, each time), then routes to the OnFailure handler once.</summary>
    [Fact]
    public async Task PlatformFault_IsRetriedByTheNodeRetryPolicy_ThenFailsToTheHandler()
    {
        var (world, provider, executor, harness, agentId, versionId) = await BuildAsync();
        await using var providerScope = provider;
        var node = N("agent1", "agent.invoke",
            ("AgentId", agentId.ToString()), ("AgentVersionId", versionId.ToString()), ("TaskInput", "Open the portal."), ("MaxAttempts", "3"), ("BackoffSeconds", "0"));
        var recording = new RecordingExecutor(executor);
        var log = new ExecutionLog();
        var runId = Guid.NewGuid();
        Guid workflowVersionId;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            (_, workflowVersionId) = await SeedWorkflowAsync(connection, world.TenantId, Guid.NewGuid(), node.NodeId,
                new[] { node, N("handler", "test.echo"), N("end", "terminal") },
                new[] { E(node.NodeId, "handler", "OnFailure"), E("handler", "end") });
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, workflowVersionId);
        }

        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { recording, new EchoExecutor(log) });
        await host.RunAsync(runId, workflowVersionId, "{}", RunTimeout);

        Assert.Equal(new[] { 1, 2, 3 }, recording.Attempts.ToArray());
        Assert.Equal(3, harness.Runs);
        Assert.All(recording.Results, r => Assert.Equal(NodeExecutionStatus.Failed, r.Status));
        Assert.Equal(1, log.For("handler").Count(r => r.RunId == runId));
    }

    /// <summary>
    /// With the default MaxAttempts (1) and no OnFailure edge the harness runs once, the node fails, and the run ends unsuccessful at the agent node carrying the plain message.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Seed a graph of one agent.invoke node with no edges and no MaxAttempts property (the default is one attempt).
    /// 2. Run it through the real DTF host with the recording executor around the real agent executor.
    /// 3. Assert one attempt, the harness ran once, the node result is Failed, and the run output is Succeeded=false at the agent node with the plain message.
    /// 4. Platform note: a run that ends on a failed path is recorded Completed with Succeeded=false (the Gateway reads the engine the same way); only an unhandled fault is Failed.
    ///    The assertion therefore pins the output (Succeeded=false, final node, message), never a Completed-means-success reading.
    /// </remarks>
    [Fact]
    public async Task PlatformFault_WithDefaultAttemptsAndNoHandler_EndsTheRunUnsuccessfulAtTheAgentNode()
    {
        var (world, provider, executor, harness, agentId, versionId) = await BuildAsync();
        await using var providerScope = provider;
        var node = N("agent1", "agent.invoke",
            ("AgentId", agentId.ToString()), ("AgentVersionId", versionId.ToString()), ("TaskInput", "Open the portal."));
        var recording = new RecordingExecutor(executor);
        var runId = Guid.NewGuid();
        Guid workflowVersionId;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            (_, workflowVersionId) = await SeedWorkflowAsync(connection, world.TenantId, Guid.NewGuid(), node.NodeId,
                new[] { node }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, workflowVersionId);
        }

        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { recording });
        var outcome = await host.RunAsync(runId, workflowVersionId, "{}", RunTimeout);

        Assert.Equal(new[] { 1 }, recording.Attempts.ToArray());
        Assert.Equal(1, harness.Runs);
        Assert.Equal(NodeExecutionStatus.Failed, recording.Results.Single().Status);
        Assert.NotNull(outcome.Output);
        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal("agent1", outcome.Output.FinalNodeId);
        Assert.Contains("BROWSER_LOW_MEMORY", outcome.Output.OutputSummary, StringComparison.Ordinal);
    }
}
