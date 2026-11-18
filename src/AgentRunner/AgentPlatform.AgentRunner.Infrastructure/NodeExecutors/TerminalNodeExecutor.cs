// File: TerminalNodeExecutor.cs
// Executor for the sample workflow's two terminal nodes ("Rejected", "Completed" -
// platform-flow-atlas.html §02) and any future graph's terminal node: a node with zero outgoing
// edges the interpreter's own GraphInterpreterService.GetNextStep already recognizes as "walk
// complete" the moment it is reached. This executor's only job is to produce a well-formed,
// idempotent NodeResult so the orchestrator has something to record as the run's final output
// (WorkflowRunOutput) - it performs no side effect of its own, which is also why it is trivially,
// unconditionally idempotent (this chunk's own Definition of Done: "every INodeExecutor is
// idempotent, or explicitly documents why it's safe not to be").
//
// The sample workflow has TWO distinct terminals with opposite meanings ("Rejected" vs
// "Completed") sharing this one node type/executor - distinguished purely by each node's own
// Properties["Outcome"] configuration (default "Succeeded"), never by a second executor type, so
// WorkflowRunOutput.Succeeded (derived from RoutingOutcome) still tells a caller which terminal a
// run actually reached.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>No-op executor for a graph's terminal ("Rejected"/"Completed"-style) nodes.</summary>
public sealed class TerminalNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "terminal";

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Idempotently marks a terminal node reached, carrying forward whatever the preceding node
    /// already produced (so a run's final <c>OutputPayloadJson</c> still reflects real work,
    /// rather than being overwritten with nothing).
    /// </summary>
    /// <param name="context">The terminal node's context.</param>
    /// <param name="cancellationToken">Unused - this executor performs no I/O.</param>
    /// <returns>
    /// A <see cref="NodeResult"/> reporting the node's configured outcome (default
    /// <see cref="NodeExecutionStatus.Succeeded"/>; "Failed" for a rejection-style terminal).
    /// </returns>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var configuredOutcome = context.Properties.TryGetValue("Outcome", out var outcomeText) ? outcomeText : nameof(NodeOutcome.Succeeded);

        // Constructed directly (not via NodeResult.Failed's factory, which requires a category) so
        // ErrorCategory stays null - reaching a "Rejected"-style terminal is a normal business
        // outcome, never a system error, per NodeOutcome.cs's own documented convention.
        var result = string.Equals(configuredOutcome, nameof(NodeOutcome.Failed), StringComparison.OrdinalIgnoreCase)
            ? new NodeResult(context.NodeId, NodeExecutionStatus.Failed, context.PreviousOutputPayloadJson, $"Run ended at terminal node '{context.NodeId}'.", ErrorCategory: null, ErrorMessage: null, ExternalEventName: null)
            : NodeResult.Succeeded(context.NodeId, context.PreviousOutputPayloadJson, outputSummary: $"Reached terminal node '{context.NodeId}'.");

        return Task.FromResult(result);
    }
}
