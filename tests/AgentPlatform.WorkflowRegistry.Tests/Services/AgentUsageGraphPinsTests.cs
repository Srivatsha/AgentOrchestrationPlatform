// File: AgentUsageGraphPinsTests.cs
// Unit tests for EfAgentUsageReader.GraphPins, the confirmation step of the Agent Hub "where used" read (security review,
// build-library-console, 2026-11-14):
//   * every GUID form the registry stores and the Runner accepts (lower, upper, braces, N, X) counts as the pin;
//   * the node type and the AgentVersionId key are compared ordinally, like the registry's own property dictionary, so a
//     look-alike ("Agent.Invoke", "agentVersionId") neither counts nor hides the real pin;
//   * hostile content (malformed JSON, nesting deeper than the parser's limit, an invalid escaped surrogate in a name or a value,
//     a huge value) is "not a hit" and never throws, so one bad graph is omitted instead of failing the whole read.

using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>GraphPins: canonical forms, ordinal matching and hostile input; see the file header.</summary>
public sealed class AgentUsageGraphPinsTests
{
    private static readonly Guid Pin = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    /// <summary>Builds a one-node graph with the given node type and raw properties JSON.</summary>
    private static string Graph(string nodeType, string propertiesJson) =>
        $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"{nodeType}\",\"DisplayName\":\"x\",\"Properties\":{propertiesJson}}}],\"Edges\":[]}}";

    /// <summary>Every form Guid.TryParse accepts (and so the Runner runs) is recognised as the pin.</summary>
    [Theory]
    [InlineData("D")]
    [InlineData("N")]
    [InlineData("B")]
    [InlineData("P")]
    [InlineData("X")]
    public void EveryGuidFormTheRunnerAccepts_IsAPin(string format)
    {
        Assert.True(EfAgentUsageReader.GraphPins(Graph("agent.invoke", $"{{\"AgentVersionId\":\"{Pin.ToString(format)}\"}}"), Pin));
        var upper = Pin.ToString(format).ToUpperInvariant();
        Assert.Equal(Guid.TryParse(upper, out _), EfAgentUsageReader.GraphPins(Graph("agent.invoke", $"{{\"AgentVersionId\":\"{upper}\"}}"), Pin));
    }

    /// <summary>The node type is compared ordinally: a differently cased type is not agent.invoke to the registry or the Runner.</summary>
    [Fact]
    public void NodeType_IsComparedOrdinally()
    {
        Assert.False(EfAgentUsageReader.GraphPins(Graph("Agent.Invoke", $"{{\"AgentVersionId\":\"{Pin}\"}}"), Pin));
    }

    /// <summary>The AgentVersionId key is compared ordinally: a look-alike key is not a pin, and placed first it does not hide the real one.</summary>
    [Fact]
    public void AgentVersionIdKey_IsComparedOrdinally_AndALookAlikeCannotHideTheRealPin()
    {
        Assert.False(EfAgentUsageReader.GraphPins(Graph("agent.invoke", $"{{\"agentVersionId\":\"{Pin}\"}}"), Pin));
        Assert.True(EfAgentUsageReader.GraphPins(Graph("agent.invoke", $"{{\"agentversionid\":\"decoy\",\"AgentVersionId\":\"{Pin}\"}}"), Pin));
    }

    /// <summary>A mention outside an agent.invoke pin, or a different id, is not a hit.</summary>
    [Fact]
    public void MentionsAndOtherIds_AreNotPins()
    {
        Assert.False(EfAgentUsageReader.GraphPins(Graph("notify.webhook", $"{{\"AgentVersionId\":\"{Pin}\"}}"), Pin));
        Assert.False(EfAgentUsageReader.GraphPins(Graph("agent.invoke", $"{{\"Note\":\"{Pin}\"}}"), Pin));
        Assert.False(EfAgentUsageReader.GraphPins(Graph("agent.invoke", $"{{\"AgentVersionId\":\"{Guid.NewGuid()}\"}}"), Pin));
        Assert.False(EfAgentUsageReader.GraphPins(Graph("agent.invoke", "[\"not\",\"an\",\"object\"]"), Pin));
    }

    /// <summary>Hostile or broken content is omitted (false) and never throws.</summary>
    [Fact]
    public void HostileContent_IsNotAHit_AndNeverThrows()
    {
        var deep = "{\"Nodes\":[" + new string('[', 5000) + new string(']', 5000) + "]}";
        var huge = Graph("agent.invoke", "{\"AgentVersionId\":\"" + new string('a', 2_000_000) + "\"}");
        var badEscapeInValue = Graph("agent.invoke", "{\"AgentVersionId\":\"\\uD800\"}");
        var badEscapeInName = "{\"Nodes\":[{\"\\uDC00\":1,\"NodeType\":\"agent.invoke\",\"Properties\":{\"AgentVersionId\":\"" + Pin + "\"}}]}";
        var badEscapeInType = Graph("\\uD800", $"{{\"AgentVersionId\":\"{Pin}\"}}");

        foreach (var json in new[] { "", "not json", "{", "null", "[]", "{\"Nodes\":5}", deep, huge, badEscapeInValue, badEscapeInType })
        {
            Assert.False(EfAgentUsageReader.GraphPins(json, Pin));
        }

        // A bad escape in an unrelated name ends the read of that graph: omitted rather than a 500.
        var ex = Record.Exception(() => EfAgentUsageReader.GraphPins(badEscapeInName, Pin));
        Assert.Null(ex);
    }

    /// <summary>A Router (agent.router) pins an agent version too, so it counts as a use; its type is compared ordinally like agent.invoke.</summary>
    [Fact]
    public void ARouterPin_CountsAsAUse()
    {
        Assert.True(EfAgentUsageReader.GraphPins(Graph("agent.router", $"{{\"AgentVersionId\":\"{Pin}\"}}"), Pin));
        Assert.False(EfAgentUsageReader.GraphPins(Graph("Agent.Router", $"{{\"AgentVersionId\":\"{Pin}\"}}"), Pin));
        Assert.False(EfAgentUsageReader.GraphPins(Graph("agent.router", $"{{\"AgentVersionId\":\"{Guid.NewGuid()}\"}}"), Pin));
    }
}
