// File: BrowserCrashNodeTests.cs
// Browser crash retry (owner 2026-11-26): the REAL AgentInvokeNodeExecutor, Agent Catalog and node execution policy over SQL Server with a stub Harness that reports a browser lost under a
// live session (HarnessOutcome.ToolPlatformFault carrying BROWSER_SESSION_LOST; the Harness and tool mapping are proven in AgentHarness.Tests and BrowserDispatchTests):
//   * a crash with no state-changing call fails the node Transient with "Browser crashed, retrying (attempt N of M)." (N the next attempt) so the node retry policy retries it;
//   * the last attempt says "Browser crashed. No attempts left (M of M).";
//   * a bad RetryAfterBrowserCrash value fails the node Validation (never retried) before the agent runs;
//   * with node MaxAttempts 3 the REAL DTF policy runs the node three times (each a fresh agent run, so a fresh browser and sign-in) and records the three plain messages in order.
// The submit rule over real pinned browser tools is proven without a database in BrowserCrashPolicyTests. Needs the SQL Server test database (AGENTPLATFORM_TEST_DATABASE=AgentPlatformOwnerTest).

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Collections.Concurrent;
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

/// <summary>A browser crash fails the agent.invoke node Transient (retried) with the plain attempt text.</summary>
public sealed class BrowserCrashNodeTests
{
    private const string LostJson = "{\"error\":\"BROWSER_SESSION_LOST\",\"category\":\"PlatformFault\",\"message\":\"The browser session is not available. Open a new browser session; the earlier one is lost.\"}";

    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    /// <summary>A stub harness that reports one failed call on a lost browser.</summary>
    private sealed class CrashingHarness : IAgentHarness
    {
        /// <summary>How many times the harness was run (one per node attempt).</summary>
        public int Runs;

        /// <inheritdoc/>
        public Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Runs);
            var records = new List<HarnessToolCallRecord> { new(1, "c1", "read_total", "{}", false, false, LostJson) };
            return Task.FromResult(new HarnessResult(HarnessOutcome.ToolPlatformFault, null, new AgentContext(request.RunId, request.NodeId, request.TenantId), 1, records, LostJson));
        }
    }

    /// <summary>Wraps a real executor and records the attempt number and result of every call.</summary>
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

    private static async Task<(World World, ServiceProvider Provider, AgentInvokeNodeExecutor Executor, CrashingHarness Harness, Guid AgentId, Guid VersionId)> BuildAsync()
    {
        var world = await CreateWorldAsync();
        var harness = new CrashingHarness();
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

    /// <summary>A crash with no state-changing call is Transient with the next-attempt text, and the last attempt says no attempts are left.</summary>
    [Fact]
    public async Task Crash_IsTransient_WithThePlainAttemptText()
    {
        var (world, provider, executor, harness, agentId, versionId) = await BuildAsync();
        await using var providerScope = provider;
        var runId = await SeedRunAsync(world.TenantId);
        var context = Context(runId, world.TenantId, agentId, versionId, "Read the total.");

        var first = await executor.ExecuteAsync(context with { Attempt = 1, MaxAttempts = 3 }, CancellationToken.None);
        var last = await executor.ExecuteAsync(context with { Attempt = 3, MaxAttempts = 3 }, CancellationToken.None);

        Assert.Equal(NodeErrorCategory.Transient, first.ErrorCategory);
        Assert.Equal("Browser crashed, retrying (attempt 2 of 3).", first.ErrorMessage);
        Assert.Equal(NodeErrorCategory.Transient, last.ErrorCategory);
        Assert.Equal("Browser crashed. No attempts left (3 of 3).", last.ErrorMessage);
        Assert.Equal(2, harness.Runs);
    }

    /// <summary>A bad RetryAfterBrowserCrash value fails the node Validation before the agent runs, and a valid value does not change a crash with no state-changing call.</summary>
    [Fact]
    public async Task OptInValue_BadIsValidation_GoodIsAccepted()
    {
        var (world, provider, executor, harness, agentId, versionId) = await BuildAsync();
        await using var providerScope = provider;
        var runId = await SeedRunAsync(world.TenantId);
        var context = Context(runId, world.TenantId, agentId, versionId, "Read the total.");

        var bad = await executor.ExecuteAsync(context with { Properties = new Dictionary<string, string>(context.Properties) { ["RetryAfterBrowserCrash"] = "sometimes" }, Attempt = 1, MaxAttempts = 3 }, CancellationToken.None);
        var good = await executor.ExecuteAsync(context with { Properties = new Dictionary<string, string>(context.Properties) { ["RetryAfterBrowserCrash"] = "true" }, Attempt = 1, MaxAttempts = 3 }, CancellationToken.None);

        Assert.Equal(NodeErrorCategory.Validation, bad.ErrorCategory);
        Assert.Equal("The node property RetryAfterBrowserCrash must be true or false.", bad.ErrorMessage);
        Assert.DoesNotContain("sometimes", bad.ErrorMessage);
        Assert.Equal(1, harness.Runs);
        Assert.Equal(NodeErrorCategory.Transient, good.ErrorCategory);
        Assert.Equal("Browser crashed, retrying (attempt 2 of 3).", good.ErrorMessage);
    }

    /// <summary>With node MaxAttempts 3 the real policy attempts the node three times, a fresh agent run each time, and the three attempts carry the plain texts in order.</summary>
    [Fact]
    public async Task Crash_IsRetriedByTheNodeRetryPolicy_WithTheAttemptTexts()
    {
        var (world, provider, executor, harness, agentId, versionId) = await BuildAsync();
        await using var providerScope = provider;
        var node = N("agent1", "agent.invoke",
            ("AgentId", agentId.ToString()), ("AgentVersionId", versionId.ToString()), ("TaskInput", "Read the total."), ("MaxAttempts", "3"), ("BackoffSeconds", "0"));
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
        Assert.Equal(
            new[] { "Browser crashed, retrying (attempt 2 of 3).", "Browser crashed, retrying (attempt 3 of 3).", "Browser crashed. No attempts left (3 of 3)." },
            recording.Results.Select(r => r.ErrorMessage).ToArray());
        Assert.Equal(1, log.For("handler").Count(r => r.RunId == runId));
    }
}
