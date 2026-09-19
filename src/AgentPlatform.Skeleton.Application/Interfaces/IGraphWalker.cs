// File: IGraphWalker.cs
// The port for the single most important piece of this chunk: the generic,
// side-effect-free algorithm that decides "given this graph and where execution
// currently is, what happens next." It is a port (not a concrete class referenced
// directly) so Infrastructure's orchestrator depends on the abstraction, and so a
// unit test can exercise the algorithm with zero DTF/SQL/HTTP in the loop.

using AgentPlatform.Skeleton.Application.Models;
using AgentPlatform.Skeleton.Domain.Entities;
using AgentPlatform.Skeleton.Domain.Enums;

namespace AgentPlatform.Skeleton.Application.Interfaces;

/// <summary>
/// Pure graph-walking logic: no I/O, no Durable Task Framework types, no
/// awareness of how a node is actually executed - only "which node is next."
/// </summary>
/// <remarks>
/// This is the seed of <c>IGraphInterpreter</c> from
/// <c>component-technical-specification.md</c> §7, scoped down to exactly the
/// decision-making the walking skeleton needs. Implementations must be safe to
/// call repeatedly with the same arguments and get the same answer - the
/// Infrastructure orchestrator calls this inline in orchestrator code, which is
/// only legal for the walking skeleton because it does no I/O and touches no
/// non-deterministic state.
/// </remarks>
public interface IGraphWalker
{
    /// <summary>Returns the step for beginning execution of a freshly loaded graph.</summary>
    /// <param name="graph">The graph to begin walking.</param>
    /// <returns>A <see cref="GraphWalkStep"/> pointing at the graph's start node.</returns>
    GraphWalkStep GetFirstStep(WorkflowGraphDocument graph);

    /// <summary>Decides what should execute after a node just finished with a given outcome.</summary>
    /// <param name="graph">The graph being walked.</param>
    /// <param name="currentNodeId">The node that just finished executing.</param>
    /// <param name="lastOutcome">How <paramref name="currentNodeId"/> finished.</param>
    /// <param name="iterationCount">How many nodes have executed so far in this run, including <paramref name="currentNodeId"/>.</param>
    /// <param name="maxIterations">The hard ceiling on node executions for one run, enforced independently of the graph author's own exit condition.</param>
    /// <returns>Either the next node to execute, or a completed step if no eligible outgoing edge exists.</returns>
    /// <exception cref="Exceptions.WorkflowGraphExecutionException">
    /// Thrown when <paramref name="iterationCount"/> reaches <paramref name="maxIterations"/> - a safety net against a
    /// graph whose loop-back edges never resolve to a terminal node.
    /// </exception>
    GraphWalkStep GetNextStep(WorkflowGraphDocument graph, string currentNodeId, NodeOutcome lastOutcome, int iterationCount, int maxIterations);
}
