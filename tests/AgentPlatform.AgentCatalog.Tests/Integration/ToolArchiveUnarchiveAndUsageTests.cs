// File: ToolArchiveUnarchiveAndUsageTests.cs
// Real-SQL proof of the build-library-console server rules (spec section 21), against the REAL stores and services
// (architect.md 6a); only the ambient caller, tenant and permission-set seams are small fakes:
//   * archive and unarchive need tools.archive (Admin only, owner decision 2026-11-14), not tools.manage; Project Owner, Author, Approver and Viewer are refused;
//   * unarchive is idempotent, a 404 for a missing or another tenant's tool, and clears ArchivedAt and nothing else, so an
//     agent version pinning the tool can be saved and published again;
//   * the opt-in list returns archived tools with their archivedAt, the default list never does;
//   * where used for a tool: the agent versions that pin its versions, tenant-scoped.
// Each test works in the fixed Test Main tenant (Acme Corp as the foreign tenant) with fixed users and uniquely named "tst-" tools.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Tool archive and unarchive permission, restoration, archived listing and tool usage on real SQL.</summary>
public sealed class ToolArchiveUnarchiveAndUsageTests
{
    private static readonly string[] OwnerCodes = { "agents.view", "agents.manage", "agents.publish", "tools.manage", "tools.publish" };
    private static readonly string[] ViewerCodes = { "agents.view" };

    /// <summary>The fixed Test Main tenant (or Acme Corp when <paramref name="foreign"/>) with an Admin, a Project Owner, an Author, an Approver and a Viewer, all fixed users.</summary>
    /// <param name="foreign">True for the foreign tenant, which these tests only create drafts in (removed by id when the test process ends).</param>
    /// <returns>The tenant id and the five actors.</returns>
    private static async Task<(Guid TenantId, Actor Admin, Actor Owner, Actor Author, Actor Approver, Actor Viewer)> NewTenantAsync(bool foreign = false)
    {
        var tenantId = foreign ? await OtherTenantAsync() : await MainTenantAsync();
        return (
            tenantId,
            ActAs(tenantId, UserFor(tenantId, 0), AdminCodes),
            ActAs(tenantId, UserFor(tenantId, 1), OwnerCodes),
            ActAs(tenantId, UserFor(tenantId, 2), AuthorCodes),
            ActAs(tenantId, UserFor(tenantId, 3), ApproverCodes),
            ActAs(tenantId, UserFor(tenantId, 4), ViewerCodes));
    }

    /// <summary>Reads a tool's ArchivedAt as seconds since 2000, or -1 when null.</summary>
    /// <param name="toolId">The tool.</param>
    /// <returns>The seconds, or -1.</returns>
    private static Task<long> ArchivedSecondsAsync(Guid toolId) =>
        ScalarAsync("SELECT ISNULL(DATEDIFF(SECOND, '2000-01-01', ArchivedAt), -1) FROM agents.Tools WHERE ToolId = @T", ("@T", toolId));

    /// <summary>Only Admin may archive and unarchive; Project Owner, Author, Approver and Viewer are refused for both and nothing changes.</summary>
    [Fact]
    public async Task ArchiveAndUnarchive_AreAllowedForAdminOnly_AndRefusedForEveryoneElse()
    {
        var (_, admin, owner, author, approver, viewer) = await NewTenantAsync();
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);

        foreach (var refused in new[] { owner, author, approver, viewer })
        {
            await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => refused.Tools.ArchiveToolAsync(toolId, default));
            await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => refused.Tools.UnarchiveToolAsync(toolId, default));
        }

        Assert.Equal(-1, await ArchivedSecondsAsync(toolId));

        await admin.Tools.ArchiveToolAsync(toolId, default);
        Assert.NotEqual(-1, await ArchivedSecondsAsync(toolId));
        foreach (var refused in new[] { author, approver, viewer })
        {
            await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => refused.Tools.UnarchiveToolAsync(toolId, default));
        }

        Assert.NotEqual(-1, await ArchivedSecondsAsync(toolId));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => owner.Tools.UnarchiveToolAsync(toolId, default));
        Assert.NotEqual(-1, await ArchivedSecondsAsync(toolId));
        await admin.Tools.UnarchiveToolAsync(toolId, default);
        Assert.Equal(-1, await ArchivedSecondsAsync(toolId));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => owner.Tools.ArchiveToolAsync(toolId, default));
        Assert.Equal(-1, await ArchivedSecondsAsync(toolId));
        await admin.Tools.ArchiveToolAsync(toolId, default);
        await admin.Tools.UnarchiveToolAsync(toolId, default);
        Assert.Equal(-1, await ArchivedSecondsAsync(toolId));
    }

    /// <summary>Unarchive is idempotent on an active tool, and a missing or another tenant's tool is the same not-found for both operations.</summary>
    [Fact]
    public async Task Unarchive_IsIdempotent_AndMissingOrForeignIsNotFound()
    {
        var (_, admin, _, author, _, _) = await NewTenantAsync();
        var (_, otherAdmin, _, _, _, _) = await NewTenantAsync(foreign: true);
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);

        await admin.Tools.UnarchiveToolAsync(toolId, default);
        await admin.Tools.UnarchiveToolAsync(toolId, default);
        Assert.Equal(-1, await ArchivedSecondsAsync(toolId));

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => admin.Tools.UnarchiveToolAsync(Guid.NewGuid(), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherAdmin.Tools.UnarchiveToolAsync(toolId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherAdmin.Tools.ArchiveToolAsync(toolId, default));
        Assert.Equal(-1, await ArchivedSecondsAsync(toolId));
    }

    /// <summary>Unarchive clears ArchivedAt only: versions are untouched, and an agent can pin and publish the tool again.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Publish a tool, archive it; an agent draft pinning it is refused.
    /// 2. Unarchive; the version content and status are unchanged and the same draft now saves and publishes.
    /// </remarks>
    [Fact]
    public async Task Unarchive_RestoresTheTool_ForAgentSaveAndPublish_AndChangesNothingElse()
    {
        var (tenantId, admin, _, author, approver, _) = await NewTenantAsync();
        var toolVersion = await PublishedToolVersionAsync(author, UniqueToolName());
        var before = (await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single();
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("Restore"), "d"), default);
        await admin.Tools.ArchiveToolAsync(before.ToolId, default);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default));

        await admin.Tools.UnarchiveToolAsync(before.ToolId, default);

        var after = (await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single();
        Assert.False(after.IsArchived);
        Assert.Equal(before, after);
        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);
        await PublishAgentAsync(approver, agentVersion);
        Assert.Equal(AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Published, (await author.AgentReader.GetVersionAsync(tenantId, agentVersion, default))!.Status);
    }

    /// <summary>The opt-in list includes archived tools with archivedAt; the default list and the explicit false list never do.</summary>
    [Fact]
    public async Task ListIncludingArchived_ReturnsArchivedTools_WithArchivedAt_AndTheDefaultListDoesNot()
    {
        var (tenantId, admin, _, author, _, _) = await NewTenantAsync();
        var (otherTenant, _, _, otherAuthor, _, _) = await NewTenantAsync(foreign: true);
        var active = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);
        var archived = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);
        var foreign = await otherAuthor.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);
        await admin.Tools.ArchiveToolAsync(archived, default);

        var normal = await author.ToolReader.ListAsync(tenantId, null, default);
        var all = await author.ToolReader.ListAsync(tenantId, null, true, default);
        var notArchived = await author.ToolReader.ListAsync(tenantId, null, false, default);

        // The tenant is shared with other tests, so every list is read through this test's own two tools.
        var own = new[] { active, archived };
        Assert.Equal(new[] { active }, normal.Select(t => t.ToolId).Where(own.Contains));
        Assert.Equal(new[] { active }, notArchived.Select(t => t.ToolId).Where(own.Contains));
        Assert.Equal(new[] { active, archived }.OrderBy(i => i), all.Select(t => t.ToolId).Where(own.Contains).OrderBy(i => i));
        Assert.DoesNotContain(all, t => t.ToolId == foreign);
        var archivedRow = all.Single(t => t.ToolId == archived);
        Assert.True(archivedRow.IsArchived);
        Assert.NotNull(archivedRow.ArchivedAt);
        Assert.False(all.Single(t => t.ToolId == active).IsArchived);
        var foreignList = (await otherAuthor.ToolReader.ListAsync(otherTenant, null, true, default)).Select(t => t.ToolId).ToList();
        Assert.Contains(foreign, foreignList);
        Assert.Empty(foreignList.Intersect(own));
    }

    /// <summary>Where used for a tool lists the agent versions that pin its versions, and never another tenant's.</summary>
    [Fact]
    public async Task ToolUsage_ListsPinningAgentVersions_TenantScoped()
    {
        var (tenantId, _, _, author, approver, _) = await NewTenantAsync();
        var (otherTenant, _, _, otherAuthor, _, _) = await NewTenantAsync(foreign: true);
        var toolVersion = await PublishedToolVersionAsync(author, UniqueToolName());
        var toolId = (await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single().ToolId;
        var agentName = FixedTestData.UniqueName("Uses");
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, agentName, "d"), default);
        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);
        var unused = await PublishedToolVersionAsync(author, UniqueToolName());
        var unusedToolId = (await author.ToolReader.GetVersionsAsync(tenantId, new[] { unused }, default)).Single().ToolId;

        var usage = await author.ToolReader.FindAgentVersionsPinningToolAsync(tenantId, toolId, default);

        var row = Assert.Single(usage);
        Assert.Equal((agentId, agentName, agentVersion, toolVersion), (row.AgentId, row.AgentName, row.AgentVersionId, row.ToolVersionId));
        Assert.Equal("Draft", row.AgentVersionStatus);
        await PublishAgentAsync(approver, agentVersion);
        Assert.Equal("Published", Assert.Single(await author.ToolReader.FindAgentVersionsPinningToolAsync(tenantId, toolId, default)).AgentVersionStatus);
        Assert.Empty(await author.ToolReader.FindAgentVersionsPinningToolAsync(tenantId, unusedToolId, default));
        Assert.Empty(await otherAuthor.ToolReader.FindAgentVersionsPinningToolAsync(otherTenant, toolId, default));
    }

    /// <summary>The agent and tool summaries carry the project name, the owner's display name and archived state added for the Agent Hub.</summary>
    [Fact]
    public async Task AgentAndToolSummaries_CarryProjectNameOwnerAndArchivedState()
    {
        var (tenantId, admin, _, author, _, _) = await NewTenantAsync();
        var projectId = await CreateProjectAsync(tenantId, author.UserId);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(projectId, FixedTestData.UniqueName("Hub"), "d"), default);
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(projectId, UniqueToolName(), "d"), default);

        var agent = (await author.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Agent;
        var tool = (await author.ToolReader.GetToolAsync(tenantId, toolId, default))!.Tool;

        Assert.Equal(projectId, agent.ProjectId);
        Assert.Equal(await ProjectNameAsync(projectId), agent.ProjectName);
        Assert.Equal(await DisplayNameAsync(author.UserId), agent.OwnerDisplayName);
        Assert.Equal(author.UserId, agent.OwnerUserId);
        Assert.False(agent.IsArchived);
        Assert.Equal(await ProjectNameAsync(projectId), tool.ProjectName);
        Assert.False(tool.IsArchived);

        await admin.Tools.ArchiveToolAsync(toolId, default);
        Assert.True((await author.ToolReader.GetToolAsync(tenantId, toolId, default))!.Tool.IsArchived);
    }
}
