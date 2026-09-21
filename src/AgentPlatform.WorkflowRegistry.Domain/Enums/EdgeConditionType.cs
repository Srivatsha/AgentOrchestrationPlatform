// File: EdgeConditionType.cs
// The graph model's edge eligibility rule, mirroring the shape build-walking-skeleton's own
// AgentPlatform.Skeleton.Domain.Enums.EdgeConditionType already established for the generic
// interpreter. Duplicated here (rather than referenced) because no shared kernel exists yet
// across components - see WorkflowGraphDocument.cs's file header for the full rationale.

namespace AgentPlatform.WorkflowRegistry.Domain.Enums;

/// <summary>The rule governing when a <see cref="Entities.GraphEdge"/> may be followed.</summary>
public enum EdgeConditionType
{
    /// <summary>Eligible regardless of the source node's outcome.</summary>
    Always,

    /// <summary>Eligible only when the source node succeeds.</summary>
    OnSuccess,

    /// <summary>Eligible only when the source node fails.</summary>
    OnFailure
}
