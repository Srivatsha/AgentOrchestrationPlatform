// File: AgentPublishWarningsTests.cs
// The non-blocking publish warning of build-connector-framework (review S4 / C45), over the real catalog services and the real database: an agent
// version that pins a definition-backed (connector) tool AND a tool that writes is published, and the publish result carries the warning
// READ_AND_WRITE_TOOLS_COMBINED. Either kind alone carries no warning. The definition-backed tool comes from the definition rig.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Agent publish warnings.</summary>
public sealed class AgentPublishWarningsTests
{
    private static async Task<Guid> PublishedWriteToolAsync(World world)
    {
        var toolId = await world.Author.Tools.CreateToolAsync(new CreateToolRequest(null, "writer_" + Guid.NewGuid().ToString("N")[..8], "Writes."), default);
        var versionId = await world.Author.Tools.SaveDraftVersionAsync(
            toolId,
            new ToolDraft("HttpApi", "{\"method\":\"POST\",\"url\":\"https://example.test/api\"}", "{\"type\":\"object\",\"properties\":{}}", ToolSideEffect.Write, null, null),
            default);
        var rowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single().RowVersion;
        await world.Approver.Tools.PublishToolVersionAsync(versionId, rowVersion);
        return versionId;
    }

    private static async Task<AgentPublishResult> PublishAgentAsync(World world, params Guid[] toolVersionIds)
    {
        var agentId = await world.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, "warn-" + Guid.NewGuid().ToString("N")[..8], "warning test"), default);
        var versionId = await world.Author.Agents.SaveDraftVersionAsync(agentId, new AgentDraft("Use the tools.", null, 5, 8000, toolVersionIds, null, null), default);
        var rowVersion = (await world.Approver.AgentReader.GetVersionAsync(world.TenantId, versionId, default))!.RowVersion;
        return await world.Approver.Agents.PublishVersionAsync(versionId, rowVersion, default);
    }

    /// <summary>S4 / C45: a definition-backed tool plus a Write tool publishes WITH the warning READ_AND_WRITE_TOOLS_COMBINED; the definition tool alone, and the Write tool alone, publish with none (and the version is Published in every case).</summary>
    [Fact]
    public async Task ReadAndWriteToolsCombined()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Items(1)));
        var writeTool = await PublishedWriteToolAsync(rig.World);

        var combined = await PublishAgentAsync(rig.World, rig.ToolVersionId, writeTool);
        var warning = Assert.Single(combined.Warnings);
        Assert.Equal(AgentCatalogWriter.ReadAndWriteToolsCombinedCode, warning.Code);
        Assert.Equal("READ_AND_WRITE_TOOLS_COMBINED", warning.Code);
        Assert.False(string.IsNullOrWhiteSpace(warning.Message));

        Assert.Empty((await PublishAgentAsync(rig.World, rig.ToolVersionId)).Warnings);
        Assert.Empty((await PublishAgentAsync(rig.World, writeTool)).Warnings);
        Assert.Equal("Published", await ScalarAsync("SELECT TOP 1 Status FROM agents.AgentVersions av INNER JOIN agents.AgentVersionTools t ON t.AgentVersionId = av.AgentVersionId WHERE t.ToolVersionId = @T ORDER BY av.CreatedAt DESC", ("@T", writeTool)));
    }
}
