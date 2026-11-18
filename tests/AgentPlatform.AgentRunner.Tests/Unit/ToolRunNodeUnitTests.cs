// File: ToolRunNodeUnitTests.cs
// Pure tests for the tool.run node (build-run-tool-step): the options parser and the orchestrator-side evaluation of the Arguments lines
// (NodeBindings.TryBuildToolArguments / TryResolveForNode). The replay test proves that evaluation is deterministic and that the node's
// activity input carries the resolved JSON object, never the authored lines.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using Xunit;

/// <summary>Options parsing and Arguments evaluation of the tool.run node.</summary>
public sealed class ToolRunNodeUnitTests
{
    /// <summary>A scope with a run input and one earlier node output.</summary>
    private static BindingScope Scope() => new(
        "{\"q\":\"abc\",\"limit\":25,\"flag\":true}",
        new Dictionary<string, RetainedOutput> { ["fetch"] = new("{\"body\":\"hello\"}", false, 16) },
        new Dictionary<string, AssetBindingValue>(),
        null);

    /// <summary>A single binding keeps its JSON type; a literal true, false or plain number keeps its type; everything else is text; members keep line order.</summary>
    [Fact]
    public void Arguments_AreTyped_AndKeepLineOrder()
    {
        var lines = "q = {{input.q}}\nlimit = {{input.limit}}\nflag = {{input.flag}}\nlit = 42\nneg = -3.5\nsw = true\ntext = id-{{nodes.fetch.output.body}}\nzip = 007\nplain = open";

        Assert.True(NodeBindings.TryBuildToolArguments(lines, Scope(), out var json, out var error), error);

        Assert.Equal("{\"q\":\"abc\",\"limit\":25,\"flag\":true,\"lit\":42,\"neg\":-3.5,\"sw\":true,\"text\":\"id-hello\",\"zip\":\"007\",\"plain\":\"open\"}", json);
    }

    /// <summary>A duplicate name, a bad name, a line with no equals sign, a binding that does not resolve and more than 50 lines are each refused with a value-free reason.</summary>
    [Theory]
    [InlineData("a = 1\na = 2")]
    [InlineData("1a = 1")]
    [InlineData("just text")]
    [InlineData("a = {{nodes.nope.output.x}}")]
    [InlineData("{\"q\":\"x\"}")]
    public void BadArgumentLines_AreRefused(string lines)
    {
        Assert.False(NodeBindings.TryBuildToolArguments(lines, Scope(), out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    /// <summary>More than 50 argument lines are refused.</summary>
    [Fact]
    public void MoreThanFiftyArguments_AreRefused()
    {
        var lines = string.Join('\n', Enumerable.Range(0, 51).Select(i => $"a{i} = {i}"));

        Assert.False(NodeBindings.TryBuildToolArguments(lines, Scope(), out _, out var error));
        Assert.Contains("at most 50", error);
    }

    /// <summary>Only Arguments of tool.run is bindable; ToolId, ToolVersionId and MaxRecords are pinned configuration.</summary>
    [Fact]
    public void OnlyArguments_IsBindable()
    {
        Assert.Equal(new[] { "Arguments" }, NodeBindings.BindableKeys("tool.run"));
    }

    /// <summary>The orchestrator-side evaluation turns the lines into one JSON object, leaves a pin containing a binding untouched (so the executor refuses it), and an empty Arguments stays empty.</summary>
    [Fact]
    public void TryResolveForNode_ReplacesArgumentsWithOneJsonObject_AndNeverTouchesThePins()
    {
        var properties = new Dictionary<string, string>
        {
            ["ToolId"] = Guid.NewGuid().ToString(),
            ["ToolVersionId"] = "{{nodes.fetch.output.body}}",
            ["Arguments"] = "q = {{input.q}}\nn = 5",
        };

        Assert.True(NodeBindings.TryResolveForNode("tool.run", properties, Scope(), out var resolved, out _, out var error), error);

        Assert.Equal("{\"q\":\"abc\",\"n\":5}", resolved["Arguments"]);
        Assert.Equal("{{nodes.fetch.output.body}}", resolved["ToolVersionId"]);
        Assert.True(NodeBindings.TryResolveForNode("tool.run", new Dictionary<string, string> { ["Arguments"] = "  " }, Scope(), out var empty, out _, out _));
        Assert.Equal("  ", empty["Arguments"]);
        Assert.False(NodeBindings.TryResolveForNode("tool.run", new Dictionary<string, string> { ["Arguments"] = "x = {{nodes.nope.output.x}}" }, Scope(), out _, out _, out var failure));
        Assert.StartsWith("Property 'Arguments'", failure);
    }

    /// <summary>The evaluation is pure: the same lines and scope give byte-identical output on every call (replay safe).</summary>
    [Fact]
    public void TryBuildToolArguments_IsDeterministic()
    {
        var lines = "q = {{input.q}}\nlimit = {{input.limit}}\nnote = x-{{nodes.fetch.output.body}}";

        NodeBindings.TryBuildToolArguments(lines, Scope(), out var first, out _);
        NodeBindings.TryBuildToolArguments(lines, Scope(), out var second, out _);

        Assert.Equal(first, second);
    }

    /// <summary>Options: the pins must be literal GUIDs, Arguments must already be a JSON object, MaxRecords must be 1 to 1,000.</summary>
    [Theory]
    [InlineData("latest", "{}", null)]
    [InlineData("00000000-0000-0000-0000-000000000001", "not json", null)]
    [InlineData("00000000-0000-0000-0000-000000000001", "[1]", null)]
    [InlineData("00000000-0000-0000-0000-000000000001", "{}", "0")]
    [InlineData("00000000-0000-0000-0000-000000000001", "{}", "1001")]
    [InlineData("00000000-0000-0000-0000-000000000001", "{}", "-5")]
    [InlineData("00000000-0000-0000-0000-000000000001", "{}", "ten")]
    public void Options_RefuseBadValues(string versionId, string arguments, string? maxRecords)
    {
        var properties = new Dictionary<string, string> { ["ToolId"] = Guid.NewGuid().ToString(), ["ToolVersionId"] = versionId, ["Arguments"] = arguments };
        if (maxRecords is not null)
        {
            properties["MaxRecords"] = maxRecords;
        }

        Assert.Throws<InvalidOperationException>(() => ToolRunNodeOptions.FromProperties(properties));
    }

    /// <summary>Options: a good bag parses, empty Arguments mean no arguments, and a missing ToolId is refused.</summary>
    [Fact]
    public void Options_ParseAGoodBag()
    {
        var toolId = Guid.NewGuid();
        var versionId = Guid.NewGuid();

        var options = ToolRunNodeOptions.FromProperties(new Dictionary<string, string>
        {
            ["ToolId"] = toolId.ToString(), ["ToolVersionId"] = versionId.ToString(), ["Arguments"] = "{\"q\":\"x\"}", ["MaxRecords"] = "1000",
        });

        Assert.Equal(toolId, options.ToolId);
        Assert.Equal(versionId, options.ToolVersionId);
        Assert.Equal("x", JsonDocument.Parse(options.ArgumentsJson).RootElement.GetProperty("q").GetString());
        Assert.Equal(1000, options.MaxRecords);
        Assert.Equal("{}", ToolRunNodeOptions.FromProperties(new Dictionary<string, string> { ["ToolId"] = toolId.ToString(), ["ToolVersionId"] = versionId.ToString() }).ArgumentsJson);
        Assert.Throws<InvalidOperationException>(() => ToolRunNodeOptions.FromProperties(new Dictionary<string, string> { ["ToolVersionId"] = versionId.ToString() }));
    }
}
