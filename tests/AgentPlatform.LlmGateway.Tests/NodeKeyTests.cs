// File: NodeKeyTests.cs
// Pins the shared node-id-to-Guid derivation (AgentPlatform.LlmGateway.Domain.NodeKey). The Agent Runner
// writes this Guid with every LLM call and the Web API Gateway derives it again to read a step's ledger
// rows back, so the value for a known node id must never change: a different algorithm would silently
// orphan every cost ledger row already recorded.

using AgentPlatform.LlmGateway.Domain;
using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

/// <summary>Tests for <see cref="NodeKey"/>.</summary>
public sealed class NodeKeyTests
{
    /// <summary>A known node id maps to a known Guid, so the Runner and the Gateway can never drift.</summary>
    [Theory]
    [InlineData("call-api", "fc4fd289-e440-aea9-fab6-da67255baf9a")]
    [InlineData("a", "b975c10c-f1c0-a8b6-31c3-99e269772661")]
    public void FromNodeId_KnownNodeId_GivesThePinnedGuid(string nodeId, string expected)
    {
        Assert.Equal(Guid.Parse(expected), NodeKey.FromNodeId(nodeId));
    }

    /// <summary>The same id always gives the same key, and different ids give different keys.</summary>
    [Fact]
    public void FromNodeId_IsStableAndDistinguishesNodes()
    {
        Assert.Equal(NodeKey.FromNodeId("validate"), NodeKey.FromNodeId("validate"));
        Assert.NotEqual(NodeKey.FromNodeId("validate"), NodeKey.FromNodeId("fix"));
    }
}
