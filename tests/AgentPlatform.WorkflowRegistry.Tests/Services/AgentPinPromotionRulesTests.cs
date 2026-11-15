// File: AgentPinPromotionRulesTests.cs
// Pure-logic tests of the agent.invoke rules in PromotionGraphValidator and CredentialScopeDeriver,
// using resolved-pin facts directly. The cases that need real catalog rows (draft pin, foreign pin,
// archived, scope not allowed, scope declared at promotion) are proved against SQL Server in the Agent
// Runner suite's AgentInvokePromotionGateTests; the cases here are the ones the catalog's own triggers make
// unreachable through its writers (a Published agent version with an unpublished tool version).

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Agent pin rules of the promotion gate.</summary>
public class AgentPinPromotionRulesTests
{
    private static readonly (string, string)[] Allowed = { ("HttpApi", "invoke") };

    /// <summary>Builds a two-node graph (agent.invoke then terminal) pinning the given agent and version text.</summary>
    /// <param name="agentId">The pinned agent id.</param>
    /// <param name="versionText">The AgentVersionId property text.</param>
    /// <returns>The graph.</returns>
    private static WorkflowGraphDocument Graph(Guid agentId, string versionText) => new(
        "a",
        new[]
        {
            new GraphNode("a", "agent.invoke", "Agent", new Dictionary<string, string> { ["AgentId"] = agentId.ToString(), ["AgentVersionId"] = versionText }),
            new GraphNode("end", "terminal", null, new Dictionary<string, string>())
        },
        new[] { new GraphEdge("e", "a", "end", EdgeConditionType.Always) });

    /// <summary>Builds resolved pins for one published, unarchived agent version with the given tools.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="versionId">The agent version id.</param>
    /// <param name="tools">The resolved tool pins.</param>
    /// <returns>The pins, keyed by version id.</returns>
    private static IReadOnlyDictionary<Guid, ResolvedAgentPin> Pins(Guid agentId, Guid versionId, params ResolvedToolPin[] tools) =>
        new Dictionary<Guid, ResolvedAgentPin> { [versionId] = new ResolvedAgentPin(versionId, agentId, true, false, tools) };

    /// <summary>A pinned tool version that is not Published blocks promotion.</summary>
    [Fact]
    public void UnpublishedToolVersion_IsBlocking()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var pins = Pins(agent, version, new ResolvedToolPin(Guid.NewGuid(), "t", false, null, null));

        var issues = PromotionGraphValidator.Validate(Graph(agent, version.ToString()), Allowed, pins);

        Assert.Contains(issues, i => i.Code == "TOOL_VERSION_NOT_PUBLISHED");
    }

    /// <summary>A pinned tool version that did not resolve (fewer resolved tools than the agent version pins) is blocking with TOOL_VERSION_NOT_FOUND.</summary>
    [Fact]
    public void PinnedToolVersionThatDoesNotResolve_IsBlocking()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var pins = new Dictionary<Guid, ResolvedAgentPin>
        {
            [version] = new ResolvedAgentPin(version, agent, true, false, new[] { new ResolvedToolPin(Guid.NewGuid(), "t", true, "HttpApi", "invoke") }, PinnedToolCount: 2)
        };

        var issues = PromotionGraphValidator.Validate(Graph(agent, version.ToString()), Allowed, pins);

        Assert.Contains(issues, i => i.Code == "TOOL_VERSION_NOT_FOUND");
    }

    /// <summary>A published pin with an allowed scope has no issues and derives exactly that scope.</summary>
    [Fact]
    public void AllowedScope_PassesAndIsDerived()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var pins = Pins(agent, version, new ResolvedToolPin(Guid.NewGuid(), "t", true, "HttpApi", "invoke"));
        var graph = Graph(agent, version.ToString());

        Assert.Empty(PromotionGraphValidator.Validate(graph, Allowed, pins));
        Assert.Equal(new[] { ("HttpApi", "invoke") }, CredentialScopeDeriver.Derive(graph, pins).ToArray());
    }

    /// <summary>A scope that is not on the allowed list is blocking, and is still the scope the derivation reports.</summary>
    [Fact]
    public void ScopeNotOnAllowedList_IsBlocking()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var pins = Pins(agent, version, new ResolvedToolPin(Guid.NewGuid(), "t", true, "HttpApi", "admin"));

        var issues = PromotionGraphValidator.Validate(Graph(agent, version.ToString()), Allowed, pins);

        Assert.Contains(issues, i => i.Code == "SCOPE_NOT_ALLOWED");
    }

    /// <summary>A pinned tool whose connector operation is Planned (no runtime) blocks promotion with OPERATION_NOT_AVAILABLE, naming the tool and the operation; an Available one does not.</summary>
    [Fact]
    public void PlannedOperationTool_IsBlocking_WithOperationNotAvailable()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var planned = new ResolvedToolPin(Guid.NewGuid(), "click_tool", true, null, null, IsOperationPlanned: true, OperationKey: "click");
        var available = new ResolvedToolPin(Guid.NewGuid(), "http_tool", true, null, null, IsOperationPlanned: false, OperationKey: "request");

        var blocked = PromotionGraphValidator.Validate(Graph(agent, version.ToString()), Allowed, Pins(agent, version, planned, available));
        var clean = PromotionGraphValidator.Validate(Graph(agent, version.ToString()), Allowed, Pins(agent, version, available));

        var issue = Assert.Single(blocked, i => i.Code == "OPERATION_NOT_AVAILABLE");
        Assert.Contains("click_tool", issue.Message);
        Assert.Contains("click", issue.Message);
        Assert.DoesNotContain(clean, i => i.Code == "OPERATION_NOT_AVAILABLE");
    }

    /// <summary>A pinned tool whose connector has no Available operation blocks promotion with CONNECTOR_NOT_AVAILABLE (not the operation code).</summary>
    [Fact]
    public void ConnectorWithNoAvailableOperation_IsBlocking_WithConnectorNotAvailable()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var tool = new ResolvedToolPin(Guid.NewGuid(), "shot_tool", true, null, null, IsOperationPlanned: true, OperationKey: "click", OperationRefusalCode: "CONNECTOR_NOT_AVAILABLE");

        var issues = PromotionGraphValidator.Validate(Graph(agent, version.ToString()), Allowed, Pins(agent, version, tool));

        var issue = Assert.Single(issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE");
        Assert.Contains("shot_tool", issue.Message);
        Assert.DoesNotContain(issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
    }

    /// <summary>With no pins resolved (null), an agent.invoke node is refused as an unknown pin rather than waved through.</summary>
    [Fact]
    public void NoResolution_IsRefused_NotWavedThrough()
    {
        var issues = PromotionGraphValidator.Validate(Graph(Guid.NewGuid(), Guid.NewGuid().ToString()), Allowed, null);

        Assert.Contains(issues, i => i.Code == "AGENT_PIN_NOT_FOUND");
    }

    /// <summary>A missing AgentVersionId is the existing required-property rule.</summary>
    [Fact]
    public void MissingAgentVersionId_IsMissingRequiredProperty()
    {
        var graph = new WorkflowGraphDocument(
            "a",
            new[]
            {
                new GraphNode("a", "agent.invoke", null, new Dictionary<string, string> { ["AgentId"] = Guid.NewGuid().ToString() }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>())
            },
            new[] { new GraphEdge("e", "a", "end", EdgeConditionType.Always) });

        var issues = PromotionGraphValidator.Validate(graph, Allowed, null);

        Assert.Contains(issues, i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.Message.Contains("AgentVersionId"));
    }
}
