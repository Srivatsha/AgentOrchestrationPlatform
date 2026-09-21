// File: GraphEdge.cs
// One directed, conditionally-eligible connection between two nodes. See GraphNode.cs's header
// for why this mirrors (without referencing) build-walking-skeleton's own graph model.

using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>
/// A directed edge from one node to another, structurally required to reference two real nodes
/// in the same <see cref="WorkflowGraphDocument"/>.
/// </summary>
public sealed class GraphEdge
{
    /// <summary>The edge's identifier, unique within its owning <see cref="WorkflowGraphDocument"/>.</summary>
    public string EdgeId { get; }

    /// <summary>The node this edge leaves from.</summary>
    public string FromNodeId { get; }

    /// <summary>The node this edge arrives at.</summary>
    public string ToNodeId { get; }

    /// <summary>The rule that decides whether this edge is eligible after <see cref="FromNodeId"/> finishes.</summary>
    public EdgeConditionType ConditionType { get; }

    /// <summary>
    /// Constructs an edge between two node identifiers with a given eligibility rule.
    /// </summary>
    /// <param name="edgeId">Non-empty, unique-within-graph identifier.</param>
    /// <param name="fromNodeId">Non-empty source node id.</param>
    /// <param name="toNodeId">Non-empty destination node id.</param>
    /// <param name="conditionType">The rule that governs when this edge may be followed.</param>
    /// <exception cref="ArgumentException">Thrown when any id argument is null/whitespace.</exception>
    public GraphEdge(string edgeId, string fromNodeId, string toNodeId, EdgeConditionType conditionType)
    {
        if (string.IsNullOrWhiteSpace(edgeId))
        {
            throw new ArgumentException("Edge id must not be null or blank.", nameof(edgeId));
        }

        if (string.IsNullOrWhiteSpace(fromNodeId))
        {
            throw new ArgumentException("From-node id must not be null or blank.", nameof(fromNodeId));
        }

        if (string.IsNullOrWhiteSpace(toNodeId))
        {
            throw new ArgumentException("To-node id must not be null or blank.", nameof(toNodeId));
        }

        EdgeId = edgeId;
        FromNodeId = fromNodeId;
        ToNodeId = toNodeId;
        ConditionType = conditionType;
    }
}
