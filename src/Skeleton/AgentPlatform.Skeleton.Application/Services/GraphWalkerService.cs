// File: GraphWalkerService.cs
// The concrete implementation of IGraphWalker - this IS the generic graph-walking
// logic the whole chunk exists to prove out, and the seed the full
// build-agent-runner-executor chunk will grow into an IGraphInterpreter. It is a
// deliberately small, pure, synchronous class: no I/O, no DTF types, no awareness
// of how a node's side effects are actually performed. That purity is what lets
// the Infrastructure orchestrator call it inline without violating the "no direct
// I/O in the orchestrator body" rule.

using System;
using AgentPlatform.Skeleton.Application.Exceptions;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Application.Models;
using AgentPlatform.Skeleton.Domain.Entities;
using AgentPlatform.Skeleton.Domain.Enums;

namespace AgentPlatform.Skeleton.Application.Services;

/// <summary>
/// Decides, given a graph and the outcome of whatever just ran, which node runs
/// next - or that the run is finished. This is the entire "interpreter" for the
/// walking skeleton: everything else (the DTF orchestrator, the node executors)
/// exists to feed this class its inputs and act on its outputs.
/// </summary>
public sealed class GraphWalkerService : IGraphWalker
{
    /// <summary>
    /// Returns the step for beginning execution of a freshly loaded graph.
    /// </summary>
    /// <param name="graph">The graph to begin walking.</param>
    /// <returns>A step pointing at the graph's declared start node.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the start node via the graph's own StartNodeId - this was
    ///    already validated to exist when the WorkflowGraphDocument was
    ///    constructed, so no further checking is needed here.
    /// 2. Wrap it as a non-complete GraphWalkStep.
    /// </remarks>
    public GraphWalkStep GetFirstStep(WorkflowGraphDocument graph)
    {
        return GraphWalkStep.ForNode(graph.GetStartNode());
    }

    /// <summary>
    /// Decides what should execute after a node just finished with a given outcome.
    /// </summary>
    /// <param name="graph">The graph being walked.</param>
    /// <param name="currentNodeId">The node that just finished executing.</param>
    /// <param name="lastOutcome">How <paramref name="currentNodeId"/> finished.</param>
    /// <param name="iterationCount">How many nodes have executed so far in this run, including <paramref name="currentNodeId"/>.</param>
    /// <param name="maxIterations">The hard ceiling on node executions for one run.</param>
    /// <returns>Either the next node to execute, or a completed step.</returns>
    /// <exception cref="WorkflowGraphExecutionException">
    /// Thrown when <paramref name="iterationCount"/> has reached <paramref name="maxIterations"/>.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Enforce the hard iteration ceiling first, independent of the graph
    ///    author's own exit condition - this is the safety net against a graph
    ///    whose loop-back edges never resolve to a terminal node, and it must be
    ///    checked before doing any edge-matching work, not after.
    /// 2. Look up the outgoing edges declared for the current node.
    /// 3. Walk them in declaration order and return the first one whose
    ///    IsEligible(lastOutcome) is true - "first match wins" is the whole
    ///    routing rule; there is no separate expression language to evaluate.
    /// 4. A node with no eligible outgoing edge (including a genuinely terminal
    ///    node with zero outgoing edges) means the walk is finished - return a
    ///    completed step rather than throwing, since "nowhere left to go" is the
    ///    normal, successful way a run ends.
    /// </remarks>
    public GraphWalkStep GetNextStep(WorkflowGraphDocument graph, string currentNodeId, NodeOutcome lastOutcome, int iterationCount, int maxIterations)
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
            if (edge.IsEligible(lastOutcome))
            {
                return GraphWalkStep.ForNode(graph.GetNode(edge.ToNodeId));
            }
        }

        return GraphWalkStep.Complete();
    }
}
