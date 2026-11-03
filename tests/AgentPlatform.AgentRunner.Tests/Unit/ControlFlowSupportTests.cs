// File: ControlFlowSupportTests.cs
// Pure unit tests for the building blocks the control-flow nodes are made of: the retry/timeout
// policy parser, the for-each collection path reader, the node option parsers, and the
// interpreter's edge-exclusion routing. The end-to-end behaviour under DTF is in
// Integration/ControlFlowDtfTests.cs.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;

using Xunit;

/// <summary>Tests for the pure control-flow support code.</summary>
public sealed class ControlFlowSupportTests
{
    private static IReadOnlyDictionary<string, string> Props(params (string, string)[] p) => p.ToDictionary(x => x.Item1, x => x.Item2);

    // ---------------------------------------------------------------- NodeExecutionPolicy

    /// <summary>No keys means "behave exactly as before".</summary>
    [Fact]
    public void Policy_NoKeys_IsInactive()
    {
        var policy = NodeExecutionPolicy.FromProperties(Props());
        Assert.False(policy.IsActive);
        Assert.Equal(1, policy.MaxAttempts);
    }

    /// <summary>Retrying without an explicit backoff gets a sensible default rather than hammering the target.</summary>
    [Fact]
    public void Policy_MaxAttemptsOnly_DefaultsBackoff()
    {
        var policy = NodeExecutionPolicy.FromProperties(Props(("MaxAttempts", "3")));
        Assert.True(policy.IsActive);
        Assert.Equal(5, policy.BackoffSeconds);
    }

    /// <summary>Backoff doubles per retry and is capped.</summary>
    [Fact]
    public void Policy_Backoff_DoublesAndCaps()
    {
        var policy = new NodeExecutionPolicy(10, 2000, 0);
        Assert.Equal(TimeSpan.FromSeconds(2000), policy.GetDelayBeforeRetry(1));
        Assert.Equal(TimeSpan.FromSeconds(NodeExecutionPolicy.MaxBackoffSeconds), policy.GetDelayBeforeRetry(2));
        Assert.Equal(TimeSpan.FromSeconds(6), new NodeExecutionPolicy(3, 3, 0).GetDelayBeforeRetry(2));
    }

    /// <summary>Out-of-range or non-numeric values are rejected loudly, never silently ignored.</summary>
    [Theory]
    [InlineData("MaxAttempts", "0")]
    [InlineData("MaxAttempts", "11")]
    [InlineData("MaxAttempts", "many")]
    [InlineData("BackoffSeconds", "-1")]
    [InlineData("TimeoutSeconds", "86401")]
    public void Policy_InvalidValue_Throws(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => NodeExecutionPolicy.FromProperties(Props((key, value))));

    // ---------------------------------------------------------------- CollectionPathReader

    /// <summary>A dotted path with an index resolves to the array's elements as raw JSON.</summary>
    [Fact]
    public void PathReader_NestedPathWithIndex_ReturnsElements()
    {
        var ok = CollectionPathReader.TryReadArray("{\"a\":{\"b\":[{\"xs\":[1,2]}]}}", "a.b[0].xs", out var items, out _);
        Assert.True(ok);
        Assert.Equal(new[] { "1", "2" }, items);
    }

    /// <summary>An empty path means the document root.</summary>
    [Fact]
    public void PathReader_EmptyPath_UsesRoot()
    {
        Assert.True(CollectionPathReader.TryReadArray("[\"x\"]", "", out var items, out _));
        Assert.Single(items);
    }

    /// <summary>Every unusable source is reported with a reason instead of an empty loop.</summary>
    [Theory]
    [InlineData(null, "xs")]
    [InlineData("not json", "xs")]
    [InlineData("{\"xs\":5}", "xs")]
    [InlineData("{\"xs\":[1]}", "ys")]
    [InlineData("{\"xs\":[1]}", "xs[3]")]
    public void PathReader_Unresolvable_ReturnsFalseWithReason(string? json, string path)
    {
        Assert.False(CollectionPathReader.TryReadArray(json, path, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    /// <summary>The per-iteration payload carries item/index/count and surfaces object fields at the root without letting them clobber the reserved names.</summary>
    [Fact]
    public void PathReader_ItemPayload_SurfacesObjectFields_WithoutClobberingReservedKeys()
    {
        var root = JsonDocument.Parse(CollectionPathReader.BuildItemPayload("{\"id\":7,\"index\":99}", 2, 5)).RootElement;
        Assert.Equal(7, root.GetProperty("id").GetInt32());
        Assert.Equal(2, root.GetProperty("index").GetInt32());
        Assert.Equal(5, root.GetProperty("count").GetInt32());
        Assert.Equal(7, root.GetProperty("item").GetProperty("id").GetInt32());
    }

    // ---------------------------------------------------------------- option parsers

    /// <summary>Wait durations honour the unit and reject nonsense.</summary>
    [Fact]
    public void WaitOptions_ParsesUnits_AndRejectsInvalid()
    {
        Assert.Equal(TimeSpan.FromMinutes(90), WaitNodeOptions.FromProperties(Props(("Duration", "1.5"), ("Unit", "hours"))).Duration);
        Assert.Throws<InvalidOperationException>(() => WaitNodeOptions.FromProperties(Props()));
        Assert.Throws<InvalidOperationException>(() => WaitNodeOptions.FromProperties(Props(("Duration", "0"))));
        Assert.Throws<InvalidOperationException>(() => WaitNodeOptions.FromProperties(Props(("Duration", "1"), ("Unit", "fortnights"))));
        Assert.Throws<InvalidOperationException>(() => WaitNodeOptions.FromProperties(Props(("Duration", "8"), ("Unit", "days"))));
    }

    /// <summary>For-each defaults and ceilings.</summary>
    [Fact]
    public void ForEachOptions_Defaults_AndLimits()
    {
        var d = ForEachNodeOptions.FromProperties(Props());
        Assert.Equal("previous", d.Source);
        Assert.Equal(ForEachNodeOptions.DefaultMaxItems, d.MaxItems);
        Assert.Throws<InvalidOperationException>(() => ForEachNodeOptions.FromProperties(Props(("MaxItems", "501"))));
        Assert.Throws<InvalidOperationException>(() => ForEachNodeOptions.FromProperties(Props(("Source", "database"))));
    }

    /// <summary>Sub-workflow target must be a real GUID.</summary>
    [Fact]
    public void SubWorkflowOptions_RequiresGuid()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, SubWorkflowNodeOptions.FromProperties(Props(("TargetWorkflowId", id.ToString()))).TargetWorkflowId);
        Assert.Throws<InvalidOperationException>(() => SubWorkflowNodeOptions.FromProperties(Props()));
        Assert.Throws<InvalidOperationException>(() => SubWorkflowNodeOptions.FromProperties(Props(("TargetWorkflowId", "my-workflow"))));
        Assert.Throws<InvalidOperationException>(() => SubWorkflowNodeOptions.FromProperties(Props(("TargetWorkflowId", Guid.Empty.ToString()))));
    }

    // ---------------------------------------------------------------- interpreter exclusion

    /// <summary>Excluded edges are skipped even when eligible, so a fork's Always branch edge is never mistaken for a failure route.</summary>
    [Fact]
    public void Interpreter_ExcludedEdges_AreSkipped()
    {
        var graph = new WorkflowGraphDocument(
            "f",
            new[] { new GraphNode("f", "parallel.fork", null, null), new GraphNode("a", "terminal", null, null), new GraphNode("h", "terminal", null, null) },
            new[]
            {
                new GraphEdge("e1", "f", "a", EdgeConditionType.Always),
                new GraphEdge("e2", "f", "h", EdgeConditionType.OnFailure)
            });
        var sut = new GraphInterpreterService(new EdgeConditionEvaluatorService());

        Assert.Equal("a", sut.GetNextStep(graph, "f", NodeOutcome.Failed, 1, 100).NextNode!.NodeId);
        Assert.Equal("h", sut.GetNextStepExcludingEdges(graph, "f", NodeOutcome.Failed, 1, 100, new HashSet<string> { "e1" }).NextNode!.NodeId);
        Assert.True(sut.GetNextStepExcludingEdges(graph, "f", NodeOutcome.Succeeded, 1, 100, new HashSet<string> { "e1" }).IsComplete);
    }
}
