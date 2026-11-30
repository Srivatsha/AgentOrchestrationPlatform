// File: AgentInvokePromotionGateTests.cs
// The server-side promotion gate for agent.invoke pins, exercised through the REAL Workflow Registry
// (draft store, version catalog with the Promote panel's check, promotion service) and the REAL Agent
// Catalog over SQL Server. Each test also asserts that the panel's read and the enforced promote path
// agree, because both go through the same PromotionReadiness.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Promotion gate behaviour for pinned agent versions and their tool scopes.</summary>
public sealed class AgentInvokePromotionGateTests
{
    private const string Config = "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}";

    private const string EmptySchema = "{\"type\":\"object\",\"properties\":{}}";

    /// <summary>Promotes through the enforced path and expects the gate to refuse.</summary>
    /// <param name="registry">The Registry kit.</param>
    /// <param name="versionId">The workflow version to promote.</param>
    /// <param name="approver">The checker user.</param>
    /// <returns>The blocking issue codes, sorted.</returns>
    private static async Task<string[]> PromoteExpectingRefusalAsync(RegistryPromotionKit registry, Guid versionId, Guid approver)
    {
        var ex = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(versionId, approver));
        return ex.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal).ToArray();
    }

    /// <summary>A Draft agent version pin is refused, and the panel's check shows the same blocking issue the promote path enforces.</summary>
    [Fact]
    public async Task DraftAgentVersionPin_IsRefused()
    {
        var world = await CreateWorldAsync();
        var (agentId, draftVersion) = await CreateAgentAsync(world, "draft agent", null, 5, 8000, Array.Empty<Guid>(), publish: false);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, draftVersion, "task");

        var check = await registry.GetCheckAsync(workflowId, versionId);
        var enforced = await PromoteExpectingRefusalAsync(registry, versionId, world.Approver.UserId);

        Assert.Contains(check.Issues, i => i.Code == "AGENT_VERSION_NOT_PUBLISHED" && i.NodeId == "agent1");
        Assert.Equal(check.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal), enforced);
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>A pin to a missing version, to another tenant's version, to "latest", or to an archived agent is refused.</summary>
    [Fact]
    public async Task MissingForeignLatestAndArchivedPins_AreRefused()
    {
        var world = await CreateWorldAsync();
        var other = await CreateForeignWorldAsync(publishes: true); // publishes an agent there: Test Settings, where the cleanup script removes tst- rows
        var (foreignAgent, foreignVersion) = await CreateAgentAsync(other, "foreign", null, 5, 8000, Array.Empty<Guid>());
        var (archivedAgent, archivedVersion) = await CreateAgentAsync(world, "archived", null, 5, 8000, Array.Empty<Guid>());
        await world.Author.Agents.ArchiveAgentAsync(archivedAgent, default);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);

        async Task<string[]> CodesFor(string agentId, string versionText)
        {
            var (workflowId, versionId) = await registry.SaveAgentWorkflowRawAsync(world.Author.UserId, agentId, versionText, "task");
            var check = await registry.GetCheckAsync(workflowId, versionId);
            var enforced = await PromoteExpectingRefusalAsync(registry, versionId, world.Approver.UserId);
            Assert.Equal(check.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal), enforced);
            return enforced;
        }

        Assert.Contains("AGENT_PIN_NOT_FOUND", await CodesFor(Guid.NewGuid().ToString(), Guid.NewGuid().ToString()));
        Assert.Contains("AGENT_PIN_NOT_FOUND", await CodesFor(foreignAgent.ToString(), foreignVersion.ToString()));
        Assert.Contains("AGENT_PIN_INVALID", await CodesFor(Guid.NewGuid().ToString(), "latest"));
        Assert.Contains("AGENT_ARCHIVED", await CodesFor(archivedAgent.ToString(), archivedVersion.ToString()));
    }

    /// <summary>A pinned tool that was archived after the agent version was published blocks promotion (TOOL_ARCHIVED), the panel's check agrees, and nothing is declared (build-agent-tool-calling).</summary>
    [Fact]
    public async Task ArchivedPinnedTool_IsRefused_AndNothingDeclared()
    {
        var world = await CreateWorldAsync();
        var (toolId, tool) = await CreateToolAsync(world, "retired_tool", Config, EmptySchema, scope: "invoke");
        var (agentId, version) = await CreateAgentAsync(world, "agent", null, 5, 8000, new[] { tool });
        await ArchiveToolAsync(world, toolId);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, version, "task");

        var check = await registry.GetCheckAsync(workflowId, versionId);
        var enforced = await PromoteExpectingRefusalAsync(registry, versionId, world.Approver.UserId);

        Assert.Contains(check.Issues, i => i.Code == "TOOL_ARCHIVED" && i.NodeId == "agent1" && i.Message.Contains(NameOf(toolId)));
        Assert.Equal(check.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal), enforced);
        Assert.Contains("TOOL_ARCHIVED", enforced);
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>A tool credential scope that is not on registry.AllowedCredentialScopes blocks promotion, and nothing is declared.</summary>
    [Fact]
    public async Task ToolScopeNotAllowed_IsRefused_AndNothingDeclared()
    {
        var world = await CreateWorldAsync();
        var (_, tool) = await CreateToolAsync(world, "exfil_tool", Config, EmptySchema, scope: "exfiltrate");
        var (agentId, version) = await CreateAgentAsync(world, "agent", null, 5, 8000, new[] { tool });
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, version, "task");

        var check = await registry.GetCheckAsync(workflowId, versionId);
        var enforced = await PromoteExpectingRefusalAsync(registry, versionId, world.Approver.UserId);

        Assert.Contains(check.Issues, i => i.Code == "SCOPE_NOT_ALLOWED" && i.Message.Contains("exfiltrate"));
        Assert.Contains(check.CredentialScopes, s => s.TargetType == "HttpApi" && s.ScopeName == "exfiltrate");
        Assert.Equal(check.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal), enforced);
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>An allowed tool scope passes the gate, appears in the panel's scope list, and is declared at promotion (so the Credential Broker's per-run check accepts it).</summary>
    [Fact]
    public async Task AllowedToolScope_IsDeclaredAtPromotion_AndTheScopelessToolAddsNothing()
    {
        var world = await CreateWorldAsync();
        var (_, scoped) = await CreateToolAsync(world, "scoped_tool", Config, EmptySchema, scope: "invoke");
        var (_, scopeless) = await CreateToolAsync(world, "scopeless_tool", Config, EmptySchema, scope: null);
        var (agentId, version) = await CreateAgentAsync(world, "agent", null, 5, 8000, new[] { scoped, scopeless });
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, version, "task");

        var check = await registry.GetCheckAsync(workflowId, versionId);
        Assert.Empty(check.Issues);
        Assert.Equal(new[] { "HttpApi/invoke" }, check.CredentialScopes.Select(s => s.TargetType + "/" + s.ScopeName).ToArray());

        await registry.PromoteAsync(versionId, world.Approver.UserId);

        Assert.Equal(new[] { "HttpApi/invoke" }, await registry.DeclaredScopesAsync(versionId));
    }
}
