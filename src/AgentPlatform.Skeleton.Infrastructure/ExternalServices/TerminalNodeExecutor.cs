// File: TerminalNodeExecutor.cs
// The trivial second node-type implementation this chunk's Definition of Done
// needs to prove the interpreter is generic ("adding a second node type doesn't
// require touching the orchestrator function's core loop"). A terminal node has no
// outgoing edges by graph construction, so this executor's only job is to mark
// arrival at it as a success - the orchestrator's loop then sees zero eligible
// outgoing edges and completes, entirely through GraphWalkerService's existing
// logic, with no orchestrator-side special case for "this is the terminal node type."

using System;
using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Skeleton.Infrastructure.ExternalServices;

/// <summary>Executes a "terminal" node - a deliberate no-op that always succeeds.</summary>
public sealed class TerminalNodeExecutor : INodeExecutor
{
    private const string TerminalNodeType = "terminal";

    private readonly ILogger<TerminalNodeExecutor> _logger;

    /// <summary>Creates the executor with a logger for run diagnostics.</summary>
    /// <param name="logger">Structured logger for this executor's activity.</param>
    public TerminalNodeExecutor(ILogger<TerminalNodeExecutor> logger)
    {
        _logger = logger;
    }

    /// <summary>Reports whether this executor handles the given node type.</summary>
    /// <param name="nodeType">The node-type discriminator from the graph document.</param>
    /// <returns><c>true</c> only for <c>"terminal"</c>.</returns>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, TerminalNodeType, StringComparison.Ordinal);

    /// <summary>
    /// Marks arrival at the terminal node as a successful, no-op completion.
    /// </summary>
    /// <param name="request">The terminal node being "executed."</param>
    /// <param name="cancellationToken">Unused - there is no I/O to cancel.</param>
    /// <returns>A completed task wrapping a <see cref="NodeOutcome.Succeeded"/> result.</returns>
    public Task<NodeExecutionResult> ExecuteAsync(NodeExecutionRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Reached terminal node {NodeId}; run is complete.", request.NodeId);
        return Task.FromResult(new NodeExecutionResult(request.NodeId, NodeOutcome.Succeeded, OutputSummary: "Run reached terminal node.", ErrorMessage: null));
    }
}
