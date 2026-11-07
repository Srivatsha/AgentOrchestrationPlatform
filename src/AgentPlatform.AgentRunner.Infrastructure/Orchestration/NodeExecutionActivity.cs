// File: NodeExecutionActivity.cs
// The single, generic DTF activity every node in a graph is executed through, regardless of node
// type. It never has a per-node-type branch itself - it resolves the right INodeExecutor via the
// registry and calls it. This, together with INodeExecutorRegistry, is what lets the
// orchestrator's core loop stay unchanged when a new node type is added (OCP, §7's DIP bullet).
//
// This activity is scheduled TWICE for a node whose executor returns AwaitingExternalEvent: once
// with NodeContext.ExternalEventPayloadJson = null (before the wait), and once more with that
// field populated (after the orchestrator's own context.WaitForExternalEvent resolves) - see
// WorkflowOrchestration.cs's own remarks for the full mechanism. This activity itself has no
// special-case branch for that: it simply calls ExecuteAsync twice with different input, exactly
// as it would for any other node re-invocation.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Activity that dispatches one node's execution to the <see cref="INodeExecutor"/> registered for its node type.</summary>
public sealed class NodeExecutionActivity : AsyncTaskActivity<NodeContext, NodeResult>
{
    private readonly INodeExecutorRegistry _executorRegistry;
    private readonly IRunStatusRecorder _statusRecorder;
    private readonly ILogger<NodeExecutionActivity> _logger;

    /// <summary>Creates the activity with the registry it resolves the concrete executor from.</summary>
    /// <param name="executorRegistry">Resolves the <see cref="INodeExecutor"/> for a given node type.</param>
    /// <param name="statusRecorder">Records the Paused, Running and Retrying statuses this activity observes.</param>
    /// <param name="logger">Structured logger for this activity's invocations.</param>
    public NodeExecutionActivity(INodeExecutorRegistry executorRegistry, IRunStatusRecorder statusRecorder, ILogger<NodeExecutionActivity> logger)
    {
        _executorRegistry = executorRegistry;
        _statusRecorder = statusRecorder;
        _logger = logger;
    }

    /// <summary>
    /// Resolves and invokes the executor for the requested node.
    /// </summary>
    /// <param name="context">The DTF task context for this activity invocation.</param>
    /// <param name="request">The node to execute and its configuration.</param>
    /// <returns>The <see cref="NodeResult"/> produced by the resolved executor.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the INodeExecutor registered for request.NodeType via the registry - entirely
    ///    data-driven, no switch over known node types here.
    /// 2. Invoke the resolved executor's ExecuteAsync, which performs the node's actual side
    ///    effects (a real Toolkit call, a real Harness turn, a real Approvals HTTP call, ...).
    /// 3. Record the run's status where this activity can see the transition, which adds no
    ///    orchestration command (so in-flight runs replay unchanged): a run coming back from an
    ///    approval wait or a retry back-off is Running again before the node executes; a node that
    ///    returned AwaitingExternalEvent has put the run in Paused; a node attempt that failed with
    ///    attempts left (and is not a Validation failure, which is never retried) puts it in Retrying.
    /// 4. Return the executor's result as-is; the orchestrator sees exactly what the executor produced.
    /// </remarks>
    protected override async Task<NodeResult> ExecuteAsync(TaskContext context, NodeContext request)
    {
        _logger.LogInformation(
            "Executing node {NodeId} of type {NodeType} (visit #{VisitCount}) for run {RunId}.",
            request.NodeId, request.NodeType, request.NodeVisitCount, request.RunId);

        if (request.ExternalEventPayloadJson is not null || request.Attempt > 1)
        {
            await RecordAsync(request.RunId, RecordedRunStatus.Running).ConfigureAwait(false);
        }

        var executor = _executorRegistry.Resolve(request.NodeType);
        var result = await executor.ExecuteAsync(request, CancellationToken.None).ConfigureAwait(false);

        if (result.Status == NodeExecutionStatus.AwaitingExternalEvent)
        {
            await RecordAsync(request.RunId, RecordedRunStatus.Paused).ConfigureAwait(false);
        }
        else if (result.Status != NodeExecutionStatus.Succeeded
            && result.ErrorCategory != NodeErrorCategory.Validation
            && request.Attempt < request.MaxAttempts)
        {
            await RecordAsync(request.RunId, RecordedRunStatus.Retrying).ConfigureAwait(false);
        }

        _logger.LogInformation("Node {NodeId} finished with status {Status}.", request.NodeId, result.Status);
        return result;
    }

    /// <summary>Records a status, logging and swallowing a failure: a status write must never fail the node.</summary>
    private async Task RecordAsync(Guid runId, RecordedRunStatus status)
    {
        try
        {
            await _statusRecorder.RecordAsync(runId.ToString(), status, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record status {Status} for run {RunId}; the list may show a stale status until the next write.", status, runId);
        }
    }
}
