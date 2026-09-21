// File: WorkflowGraphDocumentTests.cs
// Unit tests for the structural invariants WorkflowGraphDocument's constructor enforces - the
// foundation IWorkflowDefinitionStore.SaveDraftAsync's "never trust the client-side validation
// alone" requirement is built on. No database, no I/O.

using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Domain;

/// <summary>Unit tests for <see cref="WorkflowGraphDocument"/>'s structural validation.</summary>
public class WorkflowGraphDocumentTests
{
    /// <summary>Builds a minimal, opaque-type node for use as graph filler in these tests.</summary>
    private static GraphNode Node(string id) => new(id, "noop", null, null);

    /// <summary>A well-formed linear graph constructs successfully and exposes the expected
    /// node/edge shape.</summary>
    [Fact]
    public void Constructor_WithLinearValidGraph_Succeeds()
    {
        var nodes = new[] { Node("start"), Node("middle"), Node("end") };
        var edges = new[]
        {
            new GraphEdge("e1", "start", "middle", EdgeConditionType.Always),
            new GraphEdge("e2", "middle", "end", EdgeConditionType.Always)
        };

        var graph = new WorkflowGraphDocument("start", nodes, edges);

        Assert.Equal("start", graph.StartNodeId);
        Assert.Equal(3, graph.Nodes.Count);
        Assert.Single(graph.GetOutgoingEdges("start"));
        Assert.Empty(graph.GetOutgoingEdges("end"));
    }

    /// <summary>A graph with no nodes at all is rejected.</summary>
    [Fact]
    public void Constructor_WithNoNodes_Throws()
    {
        Assert.Throws<WorkflowGraphValidationException>(() =>
            new WorkflowGraphDocument("start", Array.Empty<GraphNode>(), Array.Empty<GraphEdge>()));
    }

    /// <summary>Two nodes declaring the same id are rejected.</summary>
    [Fact]
    public void Constructor_WithDuplicateNodeId_Throws()
    {
        var nodes = new[] { Node("a"), Node("a") };

        Assert.Throws<WorkflowGraphValidationException>(() =>
            new WorkflowGraphDocument("a", nodes, Array.Empty<GraphEdge>()));
    }

    /// <summary>A start node id that matches no declared node is rejected.</summary>
    [Fact]
    public void Constructor_WithUnknownStartNode_Throws()
    {
        var nodes = new[] { Node("a") };

        Assert.Throws<WorkflowGraphValidationException>(() =>
            new WorkflowGraphDocument("does-not-exist", nodes, Array.Empty<GraphEdge>()));
    }

    /// <summary>An edge referencing a node id that doesn't exist is rejected.</summary>
    [Fact]
    public void Constructor_WithEdgeToUnknownNode_Throws()
    {
        var nodes = new[] { Node("a") };
        var edges = new[] { new GraphEdge("e1", "a", "ghost", EdgeConditionType.Always) };

        Assert.Throws<WorkflowGraphValidationException>(() => new WorkflowGraphDocument("a", nodes, edges));
    }

    /// <summary>A node with no path from the start node is rejected, naming the offending node.</summary>
    [Fact]
    public void Constructor_WithUnreachableNode_Throws()
    {
        // "orphan" is a real, distinct node with no incoming edge from "start" - a classic
        // copy-paste-without-wiring mistake this component rejects at save time.
        var nodes = new[] { Node("start"), Node("orphan") };
        var edges = Array.Empty<GraphEdge>();

        var ex = Assert.Throws<WorkflowGraphValidationException>(() => new WorkflowGraphDocument("start", nodes, edges));
        Assert.Contains("orphan", ex.Message);
    }

    /// <summary>A cycle is not rejected - both nodes stay reachable from start, so cycles fall out
    /// naturally rather than needing special-case handling.</summary>
    [Fact]
    public void Constructor_WithCycle_SucceedsAndIsNotSpecialCased()
    {
        // A loop-back edge is not a distinct concept - both nodes remain reachable from start,
        // so this must succeed exactly like build-walking-skeleton's own graph model treats cycles.
        var nodes = new[] { Node("a"), Node("b") };
        var edges = new[]
        {
            new GraphEdge("e1", "a", "b", EdgeConditionType.Always),
            new GraphEdge("e2", "b", "a", EdgeConditionType.Always)
        };

        var graph = new WorkflowGraphDocument("a", nodes, edges);

        Assert.Equal(2, graph.Nodes.Count);
    }
}
