// File: DefaultGraphStructuralValidator.cs
// The concrete IGraphStructuralValidator this component wires up by default. Most structural
// rules (non-empty, unique ids, no dangling edges, full reachability from start) already live in
// WorkflowGraphDocument's own constructor - by the time a caller has one to pass here, those have
// already passed. This validator adds the checks that only make sense at the "about to persist a
// draft" boundary, not at "constructing a graph object in memory" - currently, a sane upper bound
// on graph size, guarding against a pathological payload nobody could have authored by hand.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Default <see cref="IGraphStructuralValidator"/> applying this component's
/// save-time-specific structural rules on top of Domain's own construction-time invariants.</summary>
public sealed class DefaultGraphStructuralValidator : IGraphStructuralValidator
{
    /// <summary>The maximum number of nodes a single graph document may declare.</summary>
    public const int MaxNodeCount = 2000;

    /// <summary>The maximum number of edges a single graph document may declare.</summary>
    public const int MaxEdgeCount = 8000;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject a node count above MaxNodeCount - a graph this large was not hand-authored and
    ///    is far more likely a malformed or malicious payload than a legitimate workflow.
    /// 2. Reject an edge count above MaxEdgeCount, for the same reason.
    /// 3. Every other structural rule (uniqueness, dangling references, reachability) has
    ///    already been enforced by the time this method is reached, because WorkflowGraphDocument
    ///    cannot be constructed otherwise - this method never re-checks what construction already
    ///    guaranteed.
    /// </remarks>
    public void Validate(WorkflowGraphDocument graph)
    {
        if (graph.Nodes.Count > MaxNodeCount)
        {
            throw new WorkflowGraphValidationException(
                $"Graph document declares {graph.Nodes.Count} nodes, exceeding the maximum of {MaxNodeCount}.");
        }

        if (graph.Edges.Count > MaxEdgeCount)
        {
            throw new WorkflowGraphValidationException(
                $"Graph document declares {graph.Edges.Count} edges, exceeding the maximum of {MaxEdgeCount}.");
        }

        // build-connector-framework (C44): an artifactRef binding is accepted only by node types that can receive it.
        foreach (var node in graph.Nodes)
        {
            if (ArtifactBindingRule.Refused(node.NodeType, node.Properties) is { Count: > 0 } refused)
            {
                throw new WorkflowGraphValidationException(
                    $"{ArtifactBindingRule.NotSupportedCode}: node '{node.NodeId}' ({node.NodeType}) uses an artifactRef binding in '{refused[0]}', which this node type does not accept.");
            }
        }
    }
}
