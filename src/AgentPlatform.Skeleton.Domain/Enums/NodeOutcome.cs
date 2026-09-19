// File: NodeOutcome.cs
// This file declares the small, closed set of outcomes a graph node's execution can
// produce. It lives in Domain (not Application) because the graph model itself -
// specifically GraphEdge's conditional routing - needs to reason about "did the
// previous node succeed or fail" without depending on anything outside the graph
// model. Application's node-executor contracts and DTOs reuse this same enum rather
// than inventing a parallel one, so there is exactly one vocabulary for "how did a
// node finish" across the whole skeleton.

namespace AgentPlatform.Skeleton.Domain.Enums;

/// <summary>
/// The result classification of a single graph node's execution, used by
/// <see cref="Entities.GraphEdge"/> to decide which outgoing edge to follow next.
/// </summary>
/// <remarks>
/// This is deliberately a two-value enum for the walking-skeleton slice (no
/// Transient/ToolFailure/CredentialFailure taxonomy yet - that richer error
/// classification belongs to the full Agent Runner/Executor build). Keeping it
/// minimal here means the graph-walking algorithm's edge-matching logic has an
/// exhaustive, trivially-testable switch over outcomes.
/// </remarks>
public enum NodeOutcome
{
    /// <summary>The node completed its work without error.</summary>
    Succeeded,

    /// <summary>The node's work failed; the graph interpreter should follow an OnFailure edge, if any.</summary>
    Failed
}
