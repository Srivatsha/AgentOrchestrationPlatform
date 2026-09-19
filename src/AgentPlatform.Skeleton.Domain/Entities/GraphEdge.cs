// File: GraphEdge.cs
// One directed, conditionally-eligible connection between two nodes. This is its
// own file/type (not a tuple or nested record on WorkflowGraphDocument) because it
// carries real behavior - IsEligible - that the graph-walking algorithm calls
// directly, and giving that behavior a home on the edge itself (rather than
// re-implementing the same condition-matching switch in Application) is what keeps
// the interpreter's core loop free of a per-condition-type branch.

using System;
using AgentPlatform.Skeleton.Domain.Enums;

namespace AgentPlatform.Skeleton.Domain.Entities;

/// <summary>
/// A directed edge from one node to another, eligible to be followed only when its
/// <see cref="ConditionType"/> matches the source node's actual outcome.
/// </summary>
/// <remarks>
/// A loop-back edge (one whose <c>ToNodeId</c> is an earlier node in the walk) is
/// not a distinct concept here - it is simply an edge like any other. The
/// interpreter has no special-cased "loop" handling; it only ever asks each
/// outgoing edge "are you eligible right now," which is what makes cycles fall out
/// naturally instead of needing their own primitive.
/// </remarks>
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

    /// <summary>
    /// Decides whether this edge may be followed given how its source node just finished.
    /// </summary>
    /// <param name="sourceOutcome">The outcome the source node just produced.</param>
    /// <returns><c>true</c> if this edge should be considered by the interpreter; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. <see cref="EdgeConditionType.Always"/> matches any outcome.
    /// 2. <see cref="EdgeConditionType.OnSuccess"/> matches only <see cref="NodeOutcome.Succeeded"/>.
    /// 3. <see cref="EdgeConditionType.OnFailure"/> matches only <see cref="NodeOutcome.Failed"/>.
    /// </remarks>
    public bool IsEligible(NodeOutcome sourceOutcome) => ConditionType switch
    {
        EdgeConditionType.Always => true,
        EdgeConditionType.OnSuccess => sourceOutcome == NodeOutcome.Succeeded,
        EdgeConditionType.OnFailure => sourceOutcome == NodeOutcome.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(sourceOutcome), $"Unhandled edge condition type '{ConditionType}'.")
    };
}
