// File: GraphInterpreterService.cs
// The one implementation of IGraphInterpreter this chunk ships - the real graph-walking algorithm
// component-technical-specification.md §7 describes, grown from build-walking-skeleton's own
// GraphWalkerService. Deliberately still a small, pure, synchronous class: no I/O, no DTF types,
// no awareness of how a node's side effects are actually performed - that purity is what lets the
// Infrastructure orchestrator call it inline without violating the "no direct I/O in the
// orchestrator body" rule (§7's CRITICAL determinism note).

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Domain.Exceptions;

namespace AgentPlatform.AgentRunner.Application.Services;

/// <summary>Decides, given a graph and the routing outcome of whatever just ran, which node runs next - or that the run is finished.</summary>
public sealed class GraphInterpreterService : IGraphInterpreter
{
    private readonly IEdgeConditionEvaluator _edgeConditionEvaluator;

    /// <summary>Creates the interpreter over the edge-eligibility strategy it delegates to (SRP: this class only walks, it never itself decides whether an edge matches).</summary>
    /// <param name="edgeConditionEvaluator">The strategy that decides whether one candidate edge is eligible.</param>
    public GraphInterpreterService(IEdgeConditionEvaluator edgeConditionEvaluator)
    {
        _edgeConditionEvaluator = edgeConditionEvaluator;
    }

    /// <summary>
    /// Returns the step for beginning execution of a freshly loaded graph.
    /// </summary>
    /// <param name="graph">The graph to begin walking.</param>
    /// <returns>A step pointing at the graph's declared start node.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the start node via the graph's own StartNodeId - already validated to exist when
    ///    the WorkflowGraphDocument was constructed, so no further checking is needed here.
    /// 2. Wrap it as a non-complete GraphWalkStep.
    /// </remarks>
    public GraphWalkStep GetFirstStep(WorkflowGraphDocument graph) => GraphWalkStep.ForNode(graph.GetStartNode());

    /// <summary>
    /// Decides what should execute after a node just finished with a given routing outcome.
    /// </summary>
    /// <param name="graph">The graph being walked.</param>
    /// <param name="currentNodeId">The node that just finished executing.</param>
    /// <param name="lastOutcome">How <paramref name="currentNodeId"/> finished.</param>
    /// <param name="iterationCount">How many nodes have executed so far in this run, including <paramref name="currentNodeId"/>.</param>
    /// <param name="maxIterations">The hard ceiling on node executions for one run.</param>
    /// <returns>Either the next node to execute, or a completed step.</returns>
    /// <exception cref="WorkflowGraphExecutionException">Thrown when <paramref name="iterationCount"/> has reached <paramref name="maxIterations"/>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Enforce the hard iteration ceiling first, independent of the graph author's own exit
    ///    condition - the safety net against a graph whose loop-back edges never resolve to a
    ///    terminal node, checked before any edge-matching work.
    /// 2. Look up the outgoing edges declared for the current node.
    /// 3. Walk them in declaration order via IEdgeConditionEvaluator and return the first one that
    ///    is eligible - "first match wins" is the whole routing rule; there is no separate
    ///    expression language to evaluate. This is precisely how a loop-back edge (e.g.
    ///    Fix/Transform -> Validate) is followed: it is just an edge like any other, whose
    ///    ToNodeId happens to reference an earlier node - no special "loop" primitive exists.
    /// 4. A node with no eligible outgoing edge (including a genuinely terminal node with zero
    ///    outgoing edges) means the walk is finished - return a completed step rather than
    ///    throwing, since "nowhere left to go" is the normal, successful way a run ends.
    /// </remarks>
    public GraphWalkStep GetNextStep(WorkflowGraphDocument graph, string currentNodeId, NodeOutcome lastOutcome, int iterationCount, int maxIterations) =>
        GetNextStepExcludingEdges(graph, currentNodeId, lastOutcome, iterationCount, maxIterations, new HashSet<string>());

    /// <inheritdoc />
    /// <remarks>Identical to <see cref="GetNextStep"/> (which delegates here with an empty set) except that any edge whose id is in <paramref name="excludedEdgeIds"/> is skipped before eligibility is evaluated.</remarks>
    public GraphWalkStep GetNextStepExcludingEdges(WorkflowGraphDocument graph, string currentNodeId, NodeOutcome lastOutcome, int iterationCount, int maxIterations, IReadOnlySet<string> excludedEdgeIds)
    {
        if (iterationCount >= maxIterations)
        {
            throw new WorkflowGraphExecutionException(
                $"Workflow run exceeded the hard iteration ceiling of {maxIterations} node executions " +
                $"(last node: '{currentNodeId}'). This stops a graph whose loop-back edges never reach a terminal node.");
        }

        var outgoingEdges = graph.GetOutgoingEdges(currentNodeId);
        foreach (var edge in outgoingEdges)
        {
            if (excludedEdgeIds.Contains(edge.EdgeId))
            {
                continue;
            }

            if (_edgeConditionEvaluator.IsEligible(edge, lastOutcome))
            {
                return GraphWalkStep.ForNode(graph.GetNode(edge.ToNodeId));
            }
        }

        return GraphWalkStep.Complete();
    }
}
