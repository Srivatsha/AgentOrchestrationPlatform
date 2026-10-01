// File: GraphWalkStep.cs
// A computed view returned by IGraphInterpreter - neither a Domain entity (not part of the
// graph's own identity) nor a wire DTO (nothing outside the orchestrator ever sees it). Ported
// verbatim from build-walking-skeleton's own GraphWalkStep, which this chunk's SKILL.md
// explicitly names as the seed to grow into the full component.

using AgentPlatform.AgentRunner.Domain.Entities;

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>One decision produced by <see cref="Interfaces.IGraphInterpreter"/>: either "execute this node next" or "the graph is finished."</summary>
public sealed class GraphWalkStep
{
    /// <summary>When <c>true</c>, the walk has reached a node with no eligible outgoing edge and the run should end.</summary>
    public bool IsComplete { get; }

    /// <summary>The node to execute next; <c>null</c> when <see cref="IsComplete"/> is <c>true</c>.</summary>
    public GraphNode? NextNode { get; }

    /// <summary>Private constructor - instances are only ever created via <see cref="ForNode"/> or <see cref="Complete"/>.</summary>
    /// <param name="isComplete">Whether this step represents the end of the walk.</param>
    /// <param name="nextNode">The node to run next, or <c>null</c> when complete.</param>
    private GraphWalkStep(bool isComplete, GraphNode? nextNode)
    {
        IsComplete = isComplete;
        NextNode = nextNode;
    }

    /// <summary>Creates a step instructing the interpreter to execute <paramref name="node"/> next.</summary>
    /// <param name="node">The node to execute next.</param>
    /// <returns>A non-complete <see cref="GraphWalkStep"/> wrapping <paramref name="node"/>.</returns>
    public static GraphWalkStep ForNode(GraphNode node) => new(isComplete: false, nextNode: node);

    /// <summary>Creates a step signaling that the walk has reached the end of the graph.</summary>
    /// <returns>A <see cref="GraphWalkStep"/> with <see cref="IsComplete"/> set to <c>true</c>.</returns>
    public static GraphWalkStep Complete() => new(isComplete: true, nextNode: null);
}
