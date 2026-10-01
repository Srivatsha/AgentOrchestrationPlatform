// File: GraphInterpreterServiceTests.cs
// Unit tests for the real IGraphInterpreter implementation this chunk ships. Covers §7 Step 4's
// central claim ("there is no special loop primitive, a loop is just an edge whose condition
// points backward") directly, plus the hard iteration ceiling (§7 Step 5's safety net) and the
// "first eligible edge wins" / "no eligible edge means the walk is complete" rules - all pure,
// DTF-independent behavior, run here with a real (not faked) IEdgeConditionEvaluator underneath.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Domain.Exceptions;

using Xunit;

/// <summary>Exercises the real <see cref="GraphInterpreterService"/>, composed with the real <see cref="EdgeConditionEvaluatorService"/> (never a fake stand-in for either).</summary>
public sealed class GraphInterpreterServiceTests
{
    private readonly GraphInterpreterService _sut = new(new EdgeConditionEvaluatorService());

    /// <summary>Builds the sample workflow's loop-back shape: Start -&gt; Validate -&gt;(OnFailure) Fix -&gt;(Always) Validate, Validate -&gt;(OnSuccess) End.</summary>
    private static WorkflowGraphDocument BuildLoopingGraph()
    {
        var nodes = new List<GraphNode>
        {
            new("Start", "toolkit.http", null, null),
            new("Validate", "harness.turn", null, null),
            new("Fix", "harness.turn", null, null),
            new("End", "terminal", null, null)
        };
        var edges = new List<GraphEdge>
        {
            new("e1", "Start", "Validate", EdgeConditionType.Always),
            new("e2", "Validate", "Fix", EdgeConditionType.OnFailure),
            new("e3", "Validate", "End", EdgeConditionType.OnSuccess),
            new("e4", "Fix", "Validate", EdgeConditionType.Always) // the loop-back edge
        };
        return new WorkflowGraphDocument("Start", nodes, edges);
    }

    /// <summary>GetFirstStep always resolves the graph's declared start node.</summary>
    [Fact]
    public void GetFirstStep_ReturnsDeclaredStartNode()
    {
        var graph = BuildLoopingGraph();

        var step = _sut.GetFirstStep(graph);

        Assert.False(step.IsComplete);
        Assert.Equal("Start", step.NextNode!.NodeId);
    }

    /// <summary>A Failed outcome at "Validate" follows the OnFailure edge to "Fix" - never the OnSuccess edge to "End".</summary>
    [Fact]
    public void GetNextStep_OnFailure_FollowsOnFailureEdge()
    {
        var graph = BuildLoopingGraph();

        var step = _sut.GetNextStep(graph, "Validate", NodeOutcome.Failed, iterationCount: 2, maxIterations: 100);

        Assert.False(step.IsComplete);
        Assert.Equal("Fix", step.NextNode!.NodeId);
    }

    /// <summary>
    /// The defining loop-back proof: from "Fix", an Always edge routes back to "Validate" - an
    /// earlier node in the walk - with no special-case "loop" handling anywhere in the interpreter.
    /// </summary>
    [Fact]
    public void GetNextStep_AlwaysEdgeFromFix_LoopsBackToValidate()
    {
        var graph = BuildLoopingGraph();

        var step = _sut.GetNextStep(graph, "Fix", NodeOutcome.Succeeded, iterationCount: 3, maxIterations: 100);

        Assert.False(step.IsComplete);
        Assert.Equal("Validate", step.NextNode!.NodeId);
    }

    /// <summary>A Succeeded outcome at "Validate" (the second time, after the loop) follows OnSuccess to "End".</summary>
    [Fact]
    public void GetNextStep_OnSuccess_FollowsOnSuccessEdge()
    {
        var graph = BuildLoopingGraph();

        var step = _sut.GetNextStep(graph, "Validate", NodeOutcome.Succeeded, iterationCount: 4, maxIterations: 100);

        Assert.False(step.IsComplete);
        Assert.Equal("End", step.NextNode!.NodeId);
    }

    /// <summary>A node with no eligible outgoing edge (a genuine terminal) ends the walk successfully, never throwing.</summary>
    [Fact]
    public void GetNextStep_NoEligibleEdge_ReportsComplete()
    {
        var graph = BuildLoopingGraph();

        var step = _sut.GetNextStep(graph, "End", NodeOutcome.Succeeded, iterationCount: 5, maxIterations: 100);

        Assert.True(step.IsComplete);
        Assert.Null(step.NextNode);
    }

    /// <summary>The hard iteration ceiling is enforced independent of the graph author's own exit condition - a graph whose loop-back edges never resolve to a terminal node is stopped here.</summary>
    [Fact]
    public void GetNextStep_IterationCeilingReached_ThrowsRegardlessOfGraphShape()
    {
        var graph = BuildLoopingGraph();

        var ex = Assert.Throws<WorkflowGraphExecutionException>(
            () => _sut.GetNextStep(graph, "Fix", NodeOutcome.Succeeded, iterationCount: 100, maxIterations: 100));

        Assert.Contains("100", ex.Message);
    }

    /// <summary>The first declared eligible edge wins when more than one edge from a node could match the same outcome.</summary>
    [Fact]
    public void GetNextStep_MultipleEligibleEdges_FirstDeclaredWins()
    {
        var nodes = new List<GraphNode>
        {
            new("A", "decision", null, null),
            new("B1", "terminal", null, null),
            new("B2", "terminal", null, null)
        };
        var edges = new List<GraphEdge>
        {
            new("e1", "A", "B1", EdgeConditionType.Always),
            new("e2", "A", "B2", EdgeConditionType.Always)
        };
        var graph = new WorkflowGraphDocument("A", nodes, edges);

        var step = _sut.GetNextStep(graph, "A", NodeOutcome.Succeeded, iterationCount: 1, maxIterations: 100);

        Assert.Equal("B1", step.NextNode!.NodeId);
    }
}
