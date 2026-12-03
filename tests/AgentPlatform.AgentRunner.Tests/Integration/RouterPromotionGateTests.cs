// File: RouterPromotionGateTests.cs
// The Router's validate and publish gate against the REAL Workflow Registry over SQL Server (OwnerTest) and the REAL Agent Catalog (build-router-step, 17.1a): a router agent with the
// Classifier / Router template's own schemas is published by the fixed Maker and Checker of Test Main; a graph with a Router and three lines passes the real promotion check and is
// promoted; the same graph without a fallback line gets ROUTER_FALLBACK_MISSING from the check and the real promote call refuses it; an agent that does not fit the shape (no schemas)
// is refused with ROUTER_AGENT_UNFIT. This proves the Registry resolves a Router's pin through the catalog (not only agent.invoke's) and that validate and publish use the same rule.
// Fixed test data only: Test Main, tst- names; the promotion kit removes the workflows it saved.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.RouterTestFixtures;

/// <summary>The real promotion check for a Router.</summary>
public sealed class RouterPromotionGateTests
{
    private static string EdgeOf(string line) => $"route-hit-{line}";

    private static (IReadOnlyList<(string Id, string Type, Dictionary<string, string> Properties)> Nodes, IReadOnlyList<(string From, string To)> Edges) Graph(Guid agentId, Guid versionId, string? fallback)
    {
        var props = new Dictionary<string, string>
        {
            ["AgentId"] = agentId.ToString(),
            ["AgentVersionId"] = versionId.ToString(),
            ["TaskInput"] = "{{input.message}}",
            ["Lines"] = LinesProperty(ThreeLines, EdgeOf),
        };
        if (fallback is not null)
        {
            props["FallbackLine"] = fallback;
        }

        var nodes = new List<(string, string, Dictionary<string, string>)> { ("route", "agent.router", props) };
        nodes.AddRange(ThreeLines.Select(l => ("hit-" + l.Name, "terminal", new Dictionary<string, string>())));
        return (nodes, ThreeLines.Select(l => ("route", "hit-" + l.Name)).ToList());
    }

    /// <summary>A correct Router passes the real check (the pin resolved through the catalog, the shape accepted) and is promoted.</summary>
    [Fact]
    public async Task CorrectRouter_PassesTheRealCheck_AndPromotes()
    {
        var world = await CreateWorldAsync();
        var (agentId, versionId) = await CreateRouterAgentAsync(world);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var graph = Graph(agentId, versionId, "other");
        var (workflowId, workflowVersion) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "route", graph.Nodes, graph.Edges);

        Assert.Empty((await registry.GetCheckAsync(workflowId, workflowVersion)).Issues);
        await registry.PromoteAsync(workflowVersion, world.Approver.UserId);
    }

    /// <summary>Without a fallback line the real check reports ROUTER_FALLBACK_MISSING and the real promote call refuses the version.</summary>
    [Fact]
    public async Task MissingFallback_IsRefusedAtValidateAndAtPublish()
    {
        var world = await CreateWorldAsync();
        var (agentId, versionId) = await CreateRouterAgentAsync(world);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var graph = Graph(agentId, versionId, fallback: null);
        var (workflowId, workflowVersion) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "route", graph.Nodes, graph.Edges);

        var check = await registry.GetCheckAsync(workflowId, workflowVersion);
        var issue = Assert.Single(check.Issues);
        Assert.Equal("ROUTER_FALLBACK_MISSING", issue.Code);
        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(workflowVersion, world.Approver.UserId));
        Assert.Contains(refused.Issues, i => i.Code == "ROUTER_FALLBACK_MISSING");
    }

    /// <summary>An agent without a Classifier / Router contract is refused with ROUTER_AGENT_UNFIT.</summary>
    [Fact]
    public async Task AgentThatDoesNotFitTheShape_IsRefused()
    {
        var world = await CreateWorldAsync();
        var (agentId, versionId) = await CreateAgentAsync(world, "Do something.", null, 3, 8000, Array.Empty<Guid>());
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var graph = Graph(agentId, versionId, "other");
        var (workflowId, workflowVersion) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "route", graph.Nodes, graph.Edges);

        var check = await registry.GetCheckAsync(workflowId, workflowVersion);

        Assert.Contains(check.Issues, i => i.Code == "ROUTER_AGENT_UNFIT" && i.NodeId == "route");
    }
}
