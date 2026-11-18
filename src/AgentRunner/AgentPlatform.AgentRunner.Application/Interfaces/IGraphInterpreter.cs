// File: IGraphInterpreter.cs
// component-technical-specification.md §7's SOLID section names this interface explicitly (the
// "walks the graph" half of the SRP split from INodeExecutor/IEdgeConditionEvaluator). This is
// the direct, renamed-for-the-real-build descendant of build-walking-skeleton's own IGraphWalker -
// same pure, side-effect-free contract, extended with the hard iteration ceiling and edge
// evaluation now delegated to IEdgeConditionEvaluator rather than inlined edge logic.
//
// Implementations must be safe to call repeatedly with the same arguments and get the same
// answer - the orchestrator calls this inline in orchestrator code (never as a DTF activity),
// which is only legal because it performs no I/O and touches no non-deterministic state.

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Pure graph-walking logic: no I/O, no Durable Task Framework types, no awareness of how a node is actually executed.</summary>
public interface IGraphInterpreter
{
    /// <summary>Returns the step for beginning execution of a freshly loaded graph.</summary>
    /// <param name="graph">The graph to begin walking.</param>
    /// <returns>A <see cref="GraphWalkStep"/> pointing at the graph's start node.</returns>
    GraphWalkStep GetFirstStep(WorkflowGraphDocument graph);

    /// <summary>Decides what should execute after a node just finished with a given routing outcome.</summary>
    /// <param name="graph">The graph being walked.</param>
    /// <param name="currentNodeId">The node that just finished executing.</param>
    /// <param name="lastOutcome">How <paramref name="currentNodeId"/> finished, per <see cref="Models.NodeResult.GetRoutingOutcome()"/>.</param>
    /// <param name="iterationCount">How many nodes have executed so far in this run, including <paramref name="currentNodeId"/>.</param>
    /// <param name="maxIterations">The hard ceiling on node executions for one run, enforced independently of the graph author's own exit condition.</param>
    /// <returns>Either the next node to execute, or a completed step if no eligible outgoing edge exists.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowGraphExecutionException">
    /// Thrown when <paramref name="iterationCount"/> reaches <paramref name="maxIterations"/> - the
    /// safety net against a graph whose loop-back edges never resolve to a terminal node.
    /// </exception>
    GraphWalkStep GetNextStep(WorkflowGraphDocument graph, string currentNodeId, NodeOutcome lastOutcome, int iterationCount, int maxIterations);

    /// <summary>
    /// Same routing as <see cref="GetNextStep"/>, but ignoring the listed edges. Needed by the
    /// control-flow nodes (fork, for-each) whose OUTGOING edges are not "what runs next" but the
    /// branch/body entry points the orchestrator drives itself - without the exclusion, an
    /// <c>Always</c> branch edge would be mistaken for a failure-route when the node fails.
    /// </summary>
    /// <param name="graph">The graph being walked.</param>
    /// <param name="currentNodeId">The node that just finished.</param>
    /// <param name="lastOutcome">How it finished.</param>
    /// <param name="iterationCount">Node executions so far in the current walk.</param>
    /// <param name="maxIterations">The hard ceiling on node executions for the current walk.</param>
    /// <param name="excludedEdgeIds">Edge ids that must not be considered.</param>
    /// <returns>Either the next node to execute, or a completed step.</returns>
    GraphWalkStep GetNextStepExcludingEdges(
        WorkflowGraphDocument graph,
        string currentNodeId,
        NodeOutcome lastOutcome,
        int iterationCount,
        int maxIterations,
        IReadOnlySet<string> excludedEdgeIds);
}
