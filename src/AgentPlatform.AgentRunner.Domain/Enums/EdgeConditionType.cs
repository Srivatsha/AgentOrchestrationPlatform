// File: EdgeConditionType.cs
// This component's own copy of the edge-eligibility vocabulary already established, identically,
// by build-walking-skeleton (AgentPlatform.Skeleton.Domain.Enums.EdgeConditionType) and
// build-workflow-registry (AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType) - see
// this project's own GraphEdge.cs header for why it is duplicated rather than referenced (Domain
// takes zero ProjectReferences; no shared kernel package exists yet across components). The
// Infrastructure-side mapper (Mapping/GraphDocumentMapper.cs, or the Registry-graph adapter in
// Infrastructure) is the one place a WorkflowRegistry.Domain.Enums.EdgeConditionType value is
// converted into this component's own value, never re-derived independently.
namespace AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>The rule governing when a <see cref="Entities.GraphEdge"/> may be followed after its source node finishes.</summary>
public enum EdgeConditionType
{
    /// <summary>The edge is always eligible, regardless of the source node's outcome.</summary>
    Always,

    /// <summary>The edge is eligible only when the source node's outcome was <see cref="NodeOutcome.Succeeded"/>.</summary>
    OnSuccess,

    /// <summary>The edge is eligible only when the source node's outcome was <see cref="NodeOutcome.Failed"/>.</summary>
    OnFailure
}
