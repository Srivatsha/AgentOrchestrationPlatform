// File: EdgeConditionType.cs
// Declares the kinds of condition a GraphEdge can carry. This is its own file
// (rather than a nested enum on GraphEdge) because it is referenced by both
// GraphEdge (to store the condition) and the graph-walking algorithm in the
// Application layer (to evaluate it) - giving it a top-level name keeps both
// call sites' `using` statements simple and symmetric.

namespace AgentPlatform.Skeleton.Domain.Enums;

/// <summary>
/// How a <see cref="Entities.GraphEdge"/> decides whether it is eligible to be
/// followed after its source node finishes executing.
/// </summary>
/// <remarks>
/// This is the mechanism that makes loop-back edges possible without a special
/// "loop" primitive in the graph model: an edge whose <c>ToNodeId</c> points at an
/// earlier node, combined with an <see cref="OnFailure"/> condition, IS a retry
/// loop. The interpreter never needs to know it is looping - it just keeps
/// following matching edges.
/// </remarks>
public enum EdgeConditionType
{
    /// <summary>The edge is always eligible, regardless of the source node's outcome.</summary>
    Always,

    /// <summary>The edge is eligible only when the source node's outcome was <see cref="NodeOutcome.Succeeded"/>.</summary>
    OnSuccess,

    /// <summary>The edge is eligible only when the source node's outcome was <see cref="NodeOutcome.Failed"/>.</summary>
    OnFailure
}
