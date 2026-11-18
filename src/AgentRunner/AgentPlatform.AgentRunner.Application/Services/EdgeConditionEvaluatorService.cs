// File: EdgeConditionEvaluatorService.cs
// The one implementation of IEdgeConditionEvaluator this chunk ships - the exact eligibility rule
// build-walking-skeleton's own GraphEdge.IsEligible used, moved here per §7's SOLID split (see
// IEdgeConditionEvaluator.cs's own header for why it no longer lives on the Domain entity).

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;

namespace AgentPlatform.AgentRunner.Application.Services;

/// <summary>The platform's one, fixed edge-eligibility rule: Always / OnSuccess / OnFailure matched against a node's routing outcome.</summary>
public sealed class EdgeConditionEvaluatorService : IEdgeConditionEvaluator
{
    /// <summary>
    /// Decides whether <paramref name="edge"/> may be followed given how its source node just finished.
    /// </summary>
    /// <param name="edge">The candidate outgoing edge.</param>
    /// <param name="sourceOutcome">The routing outcome the edge's source node just produced.</param>
    /// <returns><c>true</c> if this edge is eligible right now.</returns>
    /// <remarks>
    /// Steps:
    /// 1. <see cref="EdgeConditionType.Always"/> matches any outcome - this is what makes a
    ///    loop-back edge (Fix/Transform back to Validate) or an unconditional next-step edge work.
    /// 2. <see cref="EdgeConditionType.OnSuccess"/> matches only <see cref="NodeOutcome.Succeeded"/>.
    /// 3. <see cref="EdgeConditionType.OnFailure"/> matches only <see cref="NodeOutcome.Failed"/>.
    /// </remarks>
    public bool IsEligible(GraphEdge edge, NodeOutcome sourceOutcome) => edge.ConditionType switch
    {
        EdgeConditionType.Always => true,
        EdgeConditionType.OnSuccess => sourceOutcome == NodeOutcome.Succeeded,
        EdgeConditionType.OnFailure => sourceOutcome == NodeOutcome.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(edge), edge.ConditionType, $"Unhandled edge condition type on edge '{edge.EdgeId}'.")
    };
}
