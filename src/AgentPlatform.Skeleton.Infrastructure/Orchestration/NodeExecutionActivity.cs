// File: NodeExecutionActivity.cs
// The single, generic Durable Task Framework activity every node in a graph is
// executed through. It never has a per-node-type branch itself - it resolves the
// right INodeExecutor via the registry and calls it. This is exactly what lets the
// orchestrator's core loop, and this activity, stay unchanged when a new node type
// is added: only a new INodeExecutor registration is needed.

using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Interfaces;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Skeleton.Infrastructure.Orchestration;

/// <summary>Activity that dispatches one node's execution to the <see cref="INodeExecutor"/> registered for its node type.</summary>
public sealed class NodeExecutionActivity : AsyncTaskActivity<NodeExecutionRequest, NodeExecutionResult>
{
    private readonly INodeExecutorRegistry _executorRegistry;
    private readonly ILogger<NodeExecutionActivity> _logger;

    /// <summary>Creates the activity with the registry it resolves the concrete executor from.</summary>
    /// <param name="executorRegistry">Resolves the <see cref="INodeExecutor"/> for a given node type.</param>
    /// <param name="logger">Structured logger for this activity's invocations.</param>
    public NodeExecutionActivity(INodeExecutorRegistry executorRegistry, ILogger<NodeExecutionActivity> logger)
    {
        _executorRegistry = executorRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Resolves and invokes the executor for the requested node.
    /// </summary>
    /// <param name="context">The DTF task context for this activity invocation.</param>
    /// <param name="request">The node to execute and its configuration.</param>
    /// <returns>The <see cref="NodeExecutionResult"/> produced by the resolved executor.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the INodeExecutor registered for request.NodeType via the
    ///    registry - this is the one place node-type dispatch happens, and it is
    ///    entirely data-driven (no switch over known node types here).
    /// 2. Invoke the resolved executor's ExecuteAsync, which performs the node's
    ///    actual side effects (e.g. the real HTTP call for "http.action").
    /// 3. Return its result as-is; this activity adds no logic of its own beyond
    ///    dispatch and logging, so the orchestrator sees exactly what the executor produced.
    /// </remarks>
    protected override async Task<NodeExecutionResult> ExecuteAsync(TaskContext context, NodeExecutionRequest request)
    {
        _logger.LogInformation("Executing node {NodeId} of type {NodeType}.", request.NodeId, request.NodeType);
        var executor = _executorRegistry.Resolve(request.NodeType);
        var result = await executor.ExecuteAsync(request, CancellationToken.None).ConfigureAwait(false);
        _logger.LogInformation("Node {NodeId} finished with outcome {Outcome}.", request.NodeId, result.Outcome);
        return result;
    }
}
