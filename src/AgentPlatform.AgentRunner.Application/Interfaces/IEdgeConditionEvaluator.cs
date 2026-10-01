// File: IEdgeConditionEvaluator.cs
// component-technical-specification.md §7's SOLID section names this interface explicitly as a
// first-class separation from IGraphInterpreter: "IGraphInterpreter (walks the graph) is separate
// from INodeExecutor (executes one node) is separate from IEdgeConditionEvaluator (decides which
// edge to follow)." Extracted out of GraphEdge.IsEligible (which is where build-walking-skeleton's
// Tier 0 version put this same logic) so the eligibility STRATEGY is swappable independent of the
// Domain edge entity - see GraphEdge.cs's own header for why that entity stays a plain data holder.
// This is also, precisely, "how loop-back edges are followed" per §7 Step 4: there is no special
// loop primitive, a loop is just an edge whose evaluator-approved condition happens to point
// backward to an earlier node.

using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Decides whether a given edge is eligible to be followed, given how its source node just finished.</summary>
public interface IEdgeConditionEvaluator
{
    /// <summary>
    /// Reports whether <paramref name="edge"/> should be considered for traversal given <paramref name="sourceOutcome"/>.
    /// </summary>
    /// <param name="edge">The candidate outgoing edge.</param>
    /// <param name="sourceOutcome">The routing outcome the edge's source node just produced.</param>
    /// <returns><c>true</c> if this edge is eligible right now; otherwise <c>false</c>.</returns>
    bool IsEligible(GraphEdge edge, NodeOutcome sourceOutcome);
}
