// File: ExhaustedLoopIsNotRetriedDtfTests.cs
// Owner decision 2026-11-14: an agent loop that runs out of iterations or tool-call caps is NOT retried. These tests
// drive the REAL node execution policy (WorkflowOrchestration.ExecuteWithPolicyAsync and NodeExecutionActivity) on the
// real Durable Task Framework with a SQL task hub, with the REAL executors in the node seat:
//   * an agent.invoke node (real AgentInvokeNodeExecutor, real Harness, real Agent Catalog, scripted fake model) whose
//     agent keeps calling a tool until its iteration ceiling, with node MaxAttempts = 3, runs exactly ONE attempt;
//   * a harness.turn node (real HarnessActionNodeExecutor over a stub harness that reports MaxIterationsExceeded),
//     with node MaxAttempts = 3, runs exactly ONE attempt.
// Each real executor is wrapped only to record the Attempt number it was given; the wrapper changes nothing else.
// LEFT (queue step 16) for AgentInvoke_IterationCeilingExhausted_FailsOnFirstAttempt_NotRetried only (the harness test uses Test Main): it builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Collections.Concurrent;
using System.Text.Json;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>An exhausted agent or harness loop fails on the first attempt even when the node allows more attempts.</summary>
public sealed class ExhaustedLoopIsNotRetriedDtfTests
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private const string GetConfig = "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}";

    /// <summary>Wraps a real executor and records the <see cref="NodeContext.Attempt"/> of every call it receives.</summary>
    private sealed class AttemptRecordingExecutor : INodeExecutor
    {
        private readonly INodeExecutor _inner;

        /// <summary>The attempt numbers seen, in arrival order.</summary>
        public ConcurrentQueue<int> Attempts { get; } = new();

        /// <summary>Creates the wrapper over the real executor.</summary>
        /// <param name="inner">The real executor.</param>
        public AttemptRecordingExecutor(INodeExecutor inner) => _inner = inner;

        /// <inheritdoc />
        public bool CanHandle(string nodeType) => _inner.CanHandle(nodeType);

        /// <inheritdoc />
        public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
        {
            Attempts.Enqueue(context.Attempt);
            return _inner.ExecuteAsync(context, cancellationToken);
        }
    }

    /// <summary>A stub harness that always reports that the loop ran out of iterations.</summary>
    private sealed class ExhaustedHarness : IAgentHarness
    {
        /// <inheritdoc />
        public Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new HarnessResult(HarnessOutcome.MaxIterationsExceeded, null, new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid()), 10));
    }

    /// <summary>
    /// Runs a two-node graph (the node under test, then an OnFailure handler) on a fresh in-process DTF host and returns the run id and handler count.
    /// </summary>
    /// <param name="tenantId">The tenant that owns the workflow and the agent.</param>
    /// <param name="node">The node under test (MaxAttempts 3, no backoff).</param>
    /// <param name="executor">The wrapped real executor for that node type.</param>
    /// <param name="log">The shared log (the handler is an echo executor).</param>
    /// <param name="rows">The test's row set; the workflow and run are removed from it when the test ends.</param>
    /// <returns>The run id and how many times the handler ran for it.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Seed the workflow with an OnFailure edge to an echo handler, and a RunHistory row for the run.
    /// 2. Start a host holding the wrapped executor and run to completion.
    /// 3. Dispose the host and report the handler's invocation count.
    /// </remarks>
    private static async Task<(Guid RunId, int HandlerRuns)> RunWithHandlerAsync(Guid tenantId, SqlTestSupport.GraphNodeSeed node, INodeExecutor executor, ExecutionLog log, SqlTestSupport.RowSet rows)
    {
        Guid runId = Guid.NewGuid();
        Guid versionId;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            (_, versionId) = await SeedWorkflowAsync(connection, tenantId, Guid.NewGuid(), node.NodeId,
                new[] { node, N("handler", "test.echo"), N("end", "terminal") },
                new[] { E(node.NodeId, "handler", "OnFailure"), E("handler", "end") }, rows: rows);
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, versionId, rows);
        }

        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { executor, new EchoExecutor(log) });
        await host.RunAsync(runId, versionId, "{}", RunTimeout);
        return (runId, log.For("handler").Count(r => r.RunId == runId));
    }

    /// <summary>An agent.invoke whose loop exhausts its iteration ceiling with node MaxAttempts 3 is attempted once, and the failure routes to the handler.</summary>
    [Fact]
    public async Task AgentInvoke_IterationCeilingExhausted_FailsOnFirstAttempt_NotRetried()
    {
        await using var rows = new SqlTestSupport.RowSet();
        var world = await CreateWorldAsync();
        var registry = new RecordingConnectorRegistry();
        await using var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(registry);
                services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
            });
        var real = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        var (_, toolVersion) = await CreateToolAsync(world, "lookup_items", GetConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(world, "You are a helper.", null, 2, 8000, new[] { toolVersion });
        var directive = "Go.\nFAKE_TOOL_CALL: " + JsonSerializer.Serialize(new { name = "lookup_items", arguments = new { q = "x" }, repeat = true });
        var node = N("agent1", "agent.invoke",
            ("AgentId", agentId.ToString()), ("AgentVersionId", versionId.ToString()), ("TaskInput", directive), ("MaxAttempts", "3"), ("BackoffSeconds", "0"));
        var recording = new AttemptRecordingExecutor(real);

        var (_, handlerRuns) = await RunWithHandlerAsync(world.TenantId, node, recording, new ExecutionLog(), rows);

        Assert.Equal(new[] { 1 }, recording.Attempts.ToArray());
        Assert.Equal(1, handlerRuns);
    }

    /// <summary>A harness.turn whose loop reaches MaxIterationsExceeded with node MaxAttempts 3 is attempted once, and the failure routes to the handler.</summary>
    [Fact]
    public async Task HarnessTurn_MaxIterationsExceeded_FailsOnFirstAttempt_NotRetried()
    {
        await using var rows = new SqlTestSupport.RowSet();
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var node = N("turn", HarnessActionNodeExecutor.NodeType, ("MaxAttempts", "3"), ("BackoffSeconds", "0"));
        var recording = new AttemptRecordingExecutor(new HarnessActionNodeExecutor(new ExhaustedHarness(), NullLogger<HarnessActionNodeExecutor>.Instance));

        var (_, handlerRuns) = await RunWithHandlerAsync(tenantId, node, recording, new ExecutionLog(), rows);

        Assert.Equal(new[] { 1 }, recording.Attempts.ToArray());
        Assert.Equal(1, handlerRuns);
    }
}
