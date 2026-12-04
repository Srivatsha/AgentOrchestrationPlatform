// File: StepAgentCallLog.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 section 8). The per-step record of agent calls, shared by the agent.invoke and agent.router executors:
//   * the ROOT row of execution.RunAgentCalls (depth 0, the step's own agent), inserted as working when the agent is loaded and finished once when the step ends (completed, or failed with a code);
//   * for a version that pins delegate agents: the ONE shared StepAllowance (model turns and tool calls, taken from the step's own effective limits), the tree scope the nested callees spend from, and the
//     capped tree summary the step adds to its recorded output.
// RETRY PATTERN (document of the choice, see the header of migration 0086): at the start of every attempt the rows of this run and node are DELETED, then the attempt writes its own. A retried activity attempt
// therefore never duplicates or conflicts with an earlier attempt's rows (a terminal row cannot be updated, so reusing ids alone would lose the retry's result). Call ids are also deterministic, derived from the run,
// the node and the call path. A later visit of the same node in the same run (a loop-back) replaces the earlier visit's rows, the same way the step's own log is kept per node.
// Writes are best effort: the recorder logs a failed write (no secrets) and never throws, so a failing record never fails the step. Nothing here stores a prompt, input, output or secret.

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.Observability.Application.Telemetry;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>The writers the Runner needs to record agent calls.</summary>
/// <param name="Recorder">The execution.RunAgentCalls writer.</param>
/// <param name="Audit">The agent.delegated audit writer.</param>
public sealed record AgentDelegationServices(IRunAgentCallRecorder Recorder, IAgentDelegationAudit Audit);

/// <summary>The call record of one step visit: the root row, the shared allowance and the tree scope.</summary>
/// <remarks>Rows describe the LATEST execution of a node, not its history: every attempt and every later visit of the same node (NodeVisitCount 2 and up, a loop-back) first deletes the node's earlier rows and then writes its own, so the run page shows the calls of the last visit only. (The audit trail, not these rows, keeps every grant and refusal.)</remarks>
public sealed class StepAgentCallLog
{
    private readonly AgentDelegationServices? _services;
    private readonly IRunAgentCallRecorder? _recorder;
    private readonly IRunAttributionReader? _attribution;
    private readonly ILogger _logger;
    private AgentCallStart? _root;

    /// <summary>Creates the log.</summary>
    /// <param name="services">The writers (null: the step records no agent calls and cannot run a version that calls other agents).</param>
    /// <param name="attribution">Looks up the run's project (null or a failed lookup: the rows carry no project).</param>
    /// <param name="logger">Logger (NLog behind ILogger); ids and exception types only.</param>
    public StepAgentCallLog(AgentDelegationServices? services, IRunAttributionReader? attribution, ILogger logger)
    {
        _services = services;
        _recorder = services?.Recorder;
        _attribution = attribution;
        _logger = logger;
    }

    /// <summary>The usage tally of the step's own agent (its model calls only).</summary>
    public HarnessUsageTally RootUsage { get; } = new();

    /// <summary>The shared allowance of the tree; null when the version has no delegates (nothing is shared).</summary>
    public StepAllowance? Allowance { get; private set; }

    /// <summary>The tree scope; null when the version has no delegates or no writers were composed.</summary>
    public DelegationStepScope? Scope { get; private set; }

    /// <summary>The root agent's position (chain of one, depth 0); null when there is no scope.</summary>
    public DelegationPosition? RootPosition { get; private set; }

    /// <summary>Builds the tree summary for the step's output.</summary>
    /// <returns>The summary when the step's agent has delegates; otherwise null (the output then gains no member).</returns>
    public JsonObject? TreeSummary() => Scope?.Tree.ToJson();

    /// <summary>Starts the step's record: clears an earlier attempt's rows, writes the root row and prepares the shared scope.</summary>
    /// <param name="context">The node's context (run, tenant, node).</param>
    /// <param name="agent">The loaded agent.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the root row is written (or the failure was logged).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the run's project (never from a request); a failed lookup leaves it null.
    /// 2. With writers: delete this node's rows for the run, then insert the root row as working. Tag the current span with the agent's kind and depth 0.
    /// 3. For a version with delegates and writers: create the shared allowance from the step's own limits (the version's model turns and its effective per-node tool calls) and the tree scope with the depth limit.
    /// </remarks>
    public async Task BeginAsync(NodeContext context, PinnedAgent agent, CancellationToken cancellationToken)
    {
        var version = agent.Version;
        Activity.Current?.SetTag(TelemetryAttributeNames.PlatformAgentKind, version.Kind);
        Activity.Current?.SetTag(TelemetryAttributeNames.PlatformDelegationDepth, 0);
        if (_services is null || _recorder is null)
        {
            return;
        }

        Guid? projectId = null;
        if (_attribution is not null)
        {
            try
            {
                projectId = (await _attribution.GetAsync(context.TenantId, context.RunId, cancellationToken).ConfigureAwait(false)).ProjectId;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Node {NodeId}: the run's project could not be read for the agent call record ({ExceptionType}).", context.NodeId, ex.GetType().Name);
            }
        }

        var callId = AgentCallIds.Root(context.RunId, context.NodeId);
        _root = new AgentCallStart(context.RunId, context.NodeId, callId, null, context.TenantId, projectId, version.AgentId, version.AgentVersionId, version.Kind, 0, DateTime.UtcNow);
        await _recorder.ClearAsync(context.RunId, context.NodeId, cancellationToken).ConfigureAwait(false);
        await _recorder.StartAsync(_root, cancellationToken).ConfigureAwait(false);

        if (agent.Delegates.Count > 0)
        {
            Allowance = new StepAllowance(version.MaxIterations, agent.EffectiveToolCallLimits.MaxToolCallsPerNode);
            Scope = new DelegationStepScope(context.TenantId, projectId, context.RunId, context.NodeId, agent.EffectiveMaxDelegationDepth, Allowance, _services.Recorder, _services.Audit);
            RootPosition = new DelegationPosition(new[] { new DelegationLink(version.AgentId, version.AgentVersionId) }, 0, callId, version.AgentName, version.VersionNumber);
        }
    }

    /// <summary>Finishes the root row once.</summary>
    /// <param name="result">The step's result, or null when the step ended by an exception or a cancel.</param>
    /// <param name="failureCode">The upper-case code to record when there is no result (CANCELLED or ERROR).</param>
    /// <returns>A task that completes when written (or the failure was logged). Does nothing when the root row was never written.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A step that never reached the root row (a pin that cannot run) records nothing.
    /// 2. A succeeded result finishes the row completed; any other finishes it failed with the failure code or the result's error category in upper case.
    /// 3. The tokens and cost are the step's own agent's model usage (callees have their own rows).
    /// </remarks>
    public async Task EndAsync(NodeResult? result, string? failureCode)
    {
        if (_root is null || _recorder is null)
        {
            return;
        }

        var succeeded = result?.Status == NodeExecutionStatus.Succeeded;
        var code = succeeded ? null : failureCode ?? result?.ErrorCategory?.ToString().ToUpperInvariant() ?? "FAILED";
        await _recorder.FinishAsync(
            new AgentCallFinish(_root.RunId, _root.NodeId, _root.CallId, succeeded ? AgentCallStates.Completed : AgentCallStates.Failed, code, RootUsage.InputTokens, RootUsage.OutputTokens, RootUsage.CostUsd, DateTime.UtcNow),
            CancellationToken.None).ConfigureAwait(false);
        _root = null;
    }
}
