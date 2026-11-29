// File: AgentCatalogServiceIntegrationTests.cs
// The catalog's agent and tool rules against the REAL SQL Server stores and the REAL services (spec
// section 21, build-agent-catalog definition of done):
//   * a published version cannot change and editing creates the next draft;
//   * the last saver is the draft's author, so a checker cannot slip edits past maker-checker;
//   * an author cannot publish when a pinned tool writes or needs a credential scope, and may
//     self-publish a read-only, no-credential version;
//   * a tool's connector type must exist in the connector registry;
//   * cross-tenant probes behave exactly like missing records;
//   * no secret can be stored on a tool;
//   * concurrent saves and publishes converge on one draft / one publication.
// Each test works in the fixed Test Main tenant (Acme Corp as the foreign tenant) with fixed users and uniquely named "tst-" rows, so nothing depends on other data.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Agent and tool service behavior on real SQL; see the file header.</summary>
public sealed class AgentCatalogServiceIntegrationTests
{
    /// <summary>Takes the fixed Test Main tenant (or Acme Corp when <paramref name="foreign"/>) with three fixed users holding the admin, author and approver permission sets.</summary>
    /// <param name="foreign">True for the foreign tenant (Acme Corp).</param>
    /// <returns>The tenant id and one actor per role.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the fixed tenant (Acme Corp for the foreign one).
    /// 2. Pick three fixed users and build the real services for each with its role's permission codes.
    /// </remarks>
    private static async Task<(Guid TenantId, Actor Admin, Actor Author, Actor Approver)> NewTenantAsync(bool foreign = false)
    {
        var tenantId = foreign ? await OtherTenantAsync() : await MainTenantAsync();
        var admin = ActAs(tenantId, UserFor(tenantId, 0), AdminCodes);
        var author = ActAs(tenantId, UserFor(tenantId, 1), AuthorCodes);
        var approver = ActAs(tenantId, UserFor(tenantId, 2), ApproverCodes);
        return (tenantId, admin, author, approver);
    }

    /// <summary>Creates an agent through the service under the given actor.</summary>
    /// <param name="actor">The caller.</param>
    /// <param name="projectId">Optional project scope; null means tenant-wide.</param>
    /// <returns>The new agent id.</returns>
    private static Task<Guid> NewAgentAsync(Actor actor, Guid? projectId = null) =>
        actor.Agents.CreateAgentAsync(new CreateAgentRequest(projectId, FixedTestData.UniqueName("Agent"), "d"), default);

    /// <summary>UpdateAgentAsync on the real writer and store: trims and stores the new name and description, never changes the id, project, owner or
    /// versions, keeps a null field, clears an empty description, treats an unchanged or empty update as a no-op that succeeds, and refuses a bad name.</summary>
    [Fact]
    public async Task UpdateAgent_RenamesAndEdits_KeepsIdentity_NoOpSucceeds_AndValidates()
    {
        var (tenantId, admin, author, _) = await NewTenantAsync();
        var agentId = await NewAgentAsync(author);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        var before = (await author.AgentReader.GetAgentAsync(tenantId, agentId, default))!;

        await author.Agents.UpdateAgentAsync(agentId, "  Invoice Triage  ", "  Sorts invoices  ", default);
        var after = (await author.AgentReader.GetAgentAsync(tenantId, agentId, default))!;
        Assert.Equal("Invoice Triage", after.Agent.Name);
        Assert.Equal("Sorts invoices", after.Agent.Description);
        Assert.Equal(before.Agent.AgentId, after.Agent.AgentId);
        Assert.Equal(before.Agent.ProjectId, after.Agent.ProjectId);
        Assert.Equal(before.Agent.OwnerUserId, after.Agent.OwnerUserId);
        Assert.Equal(before.Agent.CreatedAt, after.Agent.CreatedAt);
        Assert.Equal(versionId, Assert.Single(after.Versions).AgentVersionId);

        await author.Agents.UpdateAgentAsync(agentId, "Invoice Triage", "Sorts invoices", default);
        await author.Agents.UpdateAgentAsync(agentId, null, null, default);
        await author.Agents.UpdateAgentAsync(agentId, "Renamed only", null, default);
        var renamedOnly = (await author.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Agent;
        Assert.Equal("Renamed only", renamedOnly.Name);
        Assert.Equal("Sorts invoices", renamedOnly.Description);

        await author.Agents.UpdateAgentAsync(agentId, null, "", default);
        Assert.Null((await author.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Agent.Description);

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.UpdateAgentAsync(agentId, "   ", null, default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.UpdateAgentAsync(agentId, new string('n', 201), null, default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.UpdateAgentAsync(agentId, null, new string('d', 1001), default));
        Assert.Equal("Renamed only", (await admin.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Agent.Name);
    }

    /// <summary>UpdateAgentAsync refuses an archived agent (conflict), another tenant's or a missing agent (not found), and a caller without agents.manage.</summary>
    [Fact]
    public async Task UpdateAgent_Refusals_ArchivedForeignMissingAndUnauthorized()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var (_, adminB, _, _) = await NewTenantAsync(foreign: true);
        var agentId = await NewAgentAsync(admin);
        var viewer = ActAs(tenantId, UserFor(tenantId, 6), new[] { "agents.view" });

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => adminB.Agents.UpdateAgentAsync(agentId, "stolen", null, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => admin.Agents.UpdateAgentAsync(Guid.NewGuid(), "x", null, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Agents.UpdateAgentAsync(agentId, "nope", null, default));
        Assert.NotEqual("stolen", (await admin.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Agent.Name);

        await admin.Agents.ArchiveAgentAsync(agentId, default);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => admin.Agents.UpdateAgentAsync(agentId, "after archive", null, default));
    }

    /// <summary>Create, draft, self-publish a read-only version, then read it back with every field.</summary>
    [Fact]
    public async Task GoldenPath_ReadOnlyAgent_SelfPublishAndReadBack()
    {
        var (tenantId, admin, author, _) = await NewTenantAsync();
        var toolVersion = await PublishedToolVersionAsync(author, UniqueToolName());
        var agentId = await NewAgentAsync(author);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion) with { ModelAlias = "HIGH-accuracy" }, default);

        await PublishAgentAsync(admin, versionId);

        var version = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.NotNull(version);
        Assert.Equal(DefinitionStatus.Published, version!.Status);
        Assert.Equal(1, version.VersionNumber);
        Assert.Equal("high-accuracy", version.ModelAlias);
        Assert.Equal(new[] { toolVersion }, version.ToolVersionIds);
        Assert.Equal(admin.UserId, version.PublishedBy);
        Assert.Equal(author.UserId, version.AuthoredBy);
        Assert.NotNull(version.PublishedAt);
    }

    /// <summary>A read-only, no-credential version may be published by its own author.</summary>
    [Fact]
    public async Task ReadOnlyVersion_CanBeSelfPublished()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var toolVersion = await PublishedToolVersionAsync(admin, UniqueToolName());
        var agentId = await NewAgentAsync(admin);
        var versionId = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);

        await PublishAgentAsync(admin, versionId);

        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status);
    }

    /// <summary>Editing after publishing creates the next draft; the published version never changes; a second save updates the same draft.</summary>
    [Fact]
    public async Task EditingAfterPublish_CreatesNextDraft_AndLeavesPublishedUntouched()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var agentId = await NewAgentAsync(admin);
        var v1 = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        await PublishAgentAsync(admin, v1);
        var before = await admin.AgentReader.GetVersionAsync(tenantId, v1, default);

        var v2 = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { SystemInstructions = "Changed." }, default);
        var v2Again = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { SystemInstructions = "Changed twice." }, default);

        Assert.NotEqual(v1, v2);
        Assert.Equal(v2, v2Again);
        var after = await admin.AgentReader.GetVersionAsync(tenantId, v1, default);
        Assert.Equal(before!.Status, after!.Status);
        Assert.Equal(before.SystemInstructions, after.SystemInstructions);
        Assert.Equal(before.ModelAlias, after.ModelAlias);
        Assert.Equal(before.MaxIterations, after.MaxIterations);
        Assert.Equal(before.MaxContextTokens, after.MaxContextTokens);
        Assert.Equal(before.AuthoredBy, after.AuthoredBy);
        Assert.Equal(before.PublishedBy, after.PublishedBy);
        Assert.Equal(before.PublishedAt, after.PublishedAt);
        Assert.Equal(before.ToolVersionIds, after.ToolVersionIds);
        var draft = (await admin.AgentReader.GetVersionAsync(tenantId, v2, default))!;
        Assert.Equal(2, draft.VersionNumber);
        Assert.Equal(DefinitionStatus.Draft, draft.Status);
        Assert.Equal("Changed twice.", draft.SystemInstructions);
        var detail = (await admin.AgentReader.GetAgentAsync(tenantId, agentId, default))!;
        Assert.Equal(new[] { 1, 2 }, detail.Versions.Select(v => v.VersionNumber).ToArray());
        Assert.Equal(v2, detail.Agent.DraftVersionId);
        Assert.Equal(v1, detail.Agent.LatestPublishedVersionId);
    }

    /// <summary>Publishing a version that is already published is a conflict, not a silent success.</summary>
    [Fact]
    public async Task PublishingTwice_IsAConflict()
    {
        var (_, admin, _, _) = await NewTenantAsync();
        var v1 = await admin.Agents.SaveDraftVersionAsync(await NewAgentAsync(admin), AgentDraft(), default);
        await PublishAgentAsync(admin, v1);

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => PublishAgentAsync(admin, v1));
    }

    /// <summary>Maker-checker: the author of a draft with a Write tool is refused; a different publisher succeeds.</summary>
    [Fact]
    public async Task WriteTool_AuthorCannotPublish_AnotherUserCan()
    {
        var (tenantId, admin, author, approver) = await NewTenantAsync();
        var writeTool = await PublishedToolVersionAsync(author, UniqueToolName(), ToolDraft(write: true));
        var agentId = await NewAgentAsync(author);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(writeTool), default);
        var authorAsPublisher = ActAs(tenantId, author.UserId, AdminCodes);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(authorAsPublisher, versionId));
        Assert.Equal(DefinitionStatus.Draft, (await admin.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status);

        await PublishAgentAsync(approver, versionId);
        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status);
    }

    /// <summary>Maker-checker also applies to a read-only tool that needs a credential scope.</summary>
    [Fact]
    public async Task CredentialScopeTool_AuthorCannotPublish()
    {
        var (tenantId, _, author, _) = await NewTenantAsync();
        var scoped = await PublishedToolVersionAsync(author, UniqueToolName(), ToolDraft(write: false, scope: "crm-read"));
        var versionId = await author.Agents.SaveDraftVersionAsync(await NewAgentAsync(author), AgentDraft(scoped), default);
        var authorAsPublisher = ActAs(tenantId, author.UserId, AdminCodes);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(authorAsPublisher, versionId));
    }

    /// <summary>The draft's author is the LAST saver: a checker who edits the draft becomes its author and can no longer publish it.</summary>
    [Fact]
    public async Task LastSaverBecomesAuthor_CheckerWhoEditsCannotPublish()
    {
        var (tenantId, admin, author, approver) = await NewTenantAsync();
        var writeTool = await PublishedToolVersionAsync(author, UniqueToolName(), ToolDraft(write: true));
        var agentId = await NewAgentAsync(author);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(writeTool), default);
        var checker = ActAs(tenantId, approver.UserId, AdminCodes);

        await checker.Agents.SaveDraftVersionAsync(agentId, AgentDraft(writeTool) with { SystemInstructions = "Checker slipped an edit in." }, default);

        var draft = (await admin.AgentReader.GetVersionAsync(tenantId, versionId, default))!;
        Assert.Equal(approver.UserId, draft.AuthoredBy);
        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(checker, versionId));
        await PublishAgentAsync(admin, versionId);
    }

    /// <summary>An agent draft cannot pin a tool version that is still a Draft, so its content cannot change after review.</summary>
    [Fact]
    public async Task SaveDraftWithUnpublishedTool_IsRefused()
    {
        var (_, _, author, _) = await NewTenantAsync();
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);
        var draftTool = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        var agentId = await NewAgentAsync(author);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(draftTool), default));
        Assert.Contains("published tool versions", ex.Message);
    }

    /// <summary>Publishing is re-validated against the CURRENT limits and aliases, not only those at save time.</summary>
    [Fact]
    public async Task Publish_RevalidatesAgainstCurrentLimits()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var versionId = await admin.Agents.SaveDraftVersionAsync(await NewAgentAsync(admin), AgentDraft() with { MaxIterations = 30 }, default);
        var tightened = ActAs(tenantId, admin.UserId, AdminCodes, new AgentCatalogLimits { MaxIterationsLimit = 5 });

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishAgentAsync(tightened, versionId));
    }

    /// <summary>Permissions are re-checked by the service: manage, publish and tools.manage are each required.</summary>
    [Fact]
    public async Task Services_RecheckPermissions()
    {
        var tenantId = await MainTenantAsync();
        var userId = FixedUser(6);
        var viewer = ActAs(tenantId, userId, new[] { "agents.view" });
        var manager = ActAs(tenantId, userId, AuthorCodes);
        var agentId = await manager.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), null), default);
        var versionId = await manager.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Agents.CreateAgentAsync(new CreateAgentRequest(null, "B", null), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Agents.ArchiveAgentAsync(agentId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => PublishAgentAsync(manager, versionId));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default));
        var publisherOnly = ActAs(tenantId, userId, new[] { "agents.publish" });
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => publisherOnly.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default));
    }

    /// <summary>Another tenant sees nothing: reads are absent, writes are not-found, and its own tool pins are refused.</summary>
    [Fact]
    public async Task CrossTenant_BehavesExactlyLikeMissing()
    {
        var (tenantA, adminA, _, _) = await NewTenantAsync();
        var (tenantB, adminB, _, _) = await NewTenantAsync(foreign: true);
        var toolA = await PublishedToolVersionAsync(adminA, UniqueToolName());
        var agentA = await NewAgentAsync(adminA);
        var versionA = await adminA.Agents.SaveDraftVersionAsync(agentA, AgentDraft(toolA), default);

        Assert.Null(await adminB.AgentReader.GetVersionAsync(tenantB, versionA, default));
        Assert.Null(await adminB.AgentReader.GetVersionAsync(tenantB, Guid.NewGuid(), default));
        Assert.Null(await adminB.AgentReader.GetAgentAsync(tenantB, agentA, default));
        Assert.DoesNotContain(await adminB.AgentReader.ListAsync(tenantB, null, default), a => a.AgentId == agentA);
        Assert.Empty(await adminB.ToolReader.GetVersionsAsync(tenantB, new[] { toolA }, default));

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => adminB.Agents.SaveDraftVersionAsync(agentA, AgentDraft(), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => adminB.Agents.SaveDraftVersionAsync(Guid.NewGuid(), AgentDraft(), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => PublishAgentAsync(adminB, versionA));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => PublishAgentAsync(adminB, Guid.NewGuid()));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => adminB.Agents.ArchiveAgentAsync(agentA, default));

        var ownAgent = await NewAgentAsync(adminB);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => adminB.Agents.SaveDraftVersionAsync(ownAgent, AgentDraft(toolA), default));
        Assert.NotNull(await adminA.AgentReader.GetVersionAsync(tenantA, versionA, default));
    }

    /// <summary>Archived agents leave the list, but their published versions stay readable by id.</summary>
    [Fact]
    public async Task ArchivedAgent_LeavesListButKeepsPublishedVersionsReadable()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var agentId = await NewAgentAsync(admin);
        var versionId = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        await PublishAgentAsync(admin, versionId);
        Assert.Contains(await admin.AgentReader.ListAsync(tenantId, null, default), a => a.AgentId == agentId);

        await admin.Agents.ArchiveAgentAsync(agentId, default);
        await admin.Agents.ArchiveAgentAsync(agentId, default);

        Assert.DoesNotContain(await admin.AgentReader.ListAsync(tenantId, null, default), a => a.AgentId == agentId);
        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default));
    }

    /// <summary>A project id must belong to the caller's tenant; a project-scoped tool cannot be pinned by another project's agent; the list filter keeps tenant-wide items.</summary>
    [Fact]
    public async Task ProjectScoping_ValidatedAndEnforced()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var (otherTenant, _, _, _) = await NewTenantAsync(foreign: true);
        var projectA = await CreateProjectAsync(tenantId, admin.UserId);
        var projectB = await CreateProjectAsync(tenantId, admin.UserId);
        var foreignProject = await CreateProjectAsync(otherTenant, ForeignUser);

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => admin.Agents.CreateAgentAsync(new CreateAgentRequest(foreignProject, "X", null), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => admin.Agents.CreateAgentAsync(new CreateAgentRequest(Guid.NewGuid(), "X", null), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => admin.Tools.CreateToolAsync(new CreateToolRequest(foreignProject, UniqueToolName(), "d"), default));

        var toolInA = await admin.Tools.CreateToolAsync(new CreateToolRequest(projectA, UniqueToolName(), "d"), default);
        var toolVersion = await admin.Tools.SaveDraftVersionAsync(toolInA, ToolDraft(), default);
        await PublishToolAsync(admin, toolVersion);
        var agentInA = await NewAgentAsync(admin, projectA);
        var agentInB = await NewAgentAsync(admin, projectB);
        var tenantWide = await NewAgentAsync(admin);

        await admin.Agents.SaveDraftVersionAsync(agentInA, AgentDraft(toolVersion), default);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => admin.Agents.SaveDraftVersionAsync(agentInB, AgentDraft(toolVersion), default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => admin.Agents.SaveDraftVersionAsync(tenantWide, AgentDraft(toolVersion), default));

        var inA = (await admin.AgentReader.ListAsync(tenantId, projectA, default)).Select(a => a.AgentId).ToList();
        Assert.Contains(agentInA, inA);
        Assert.Contains(tenantWide, inA);
        Assert.DoesNotContain(agentInB, inA);
    }

    /// <summary>Concurrent first saves converge on ONE draft; concurrent saves after a publish create exactly one next draft.</summary>
    [Fact]
    public async Task ConcurrentSaves_ConvergeOnOneDraftAndDistinctVersionNumbers()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var agentId = await NewAgentAsync(admin);

        var firstWave = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { SystemInstructions = $"save {i}" }, default)));
        Assert.Single(firstWave.Distinct());
        await PublishAgentAsync(admin, firstWave[0]);

        var secondWave = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { SystemInstructions = $"edit {i}" }, default)));
        Assert.Single(secondWave.Distinct());

        var versions = (await admin.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Versions;
        Assert.Equal(new[] { 1, 2 }, versions.Select(v => v.VersionNumber).OrderBy(n => n).ToArray());
        Assert.Equal(1, versions.Count(v => v.Status == DefinitionStatus.Draft));
    }

    /// <summary>Two concurrent publishes of one draft: exactly one wins, the other is a conflict, and the row is published once.</summary>
    [Fact]
    public async Task ConcurrentPublish_ExactlyOneWins()
    {
        var (tenantId, admin, _, approver) = await NewTenantAsync();
        var versionId = await admin.Agents.SaveDraftVersionAsync(await NewAgentAsync(admin), AgentDraft(), default);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(async i =>
            {
                try
                {
                    await PublishAgentAsync(i % 2 == 0 ? admin : approver, versionId);
                    return "ok";
                }
                catch (AgentCatalogConflictException)
                {
                    return "conflict";
                }
            }));

        Assert.Equal(1, results.Count(r => r == "ok"));
        Assert.Equal(5, results.Count(r => r == "conflict"));
        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status);
    }

    /// <summary>A tool whose connector type is not in the connector registry cannot be saved, and nothing is written.</summary>
    [Fact]
    public async Task Tool_UnknownConnectorType_IsRefusedAndNothingWritten()
    {
        var (_, admin, _, _) = await NewTenantAsync();
        var toolId = await admin.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => admin.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: "NoSuchConnector"), default));

        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));
    }

    /// <summary>A secret in a tool's operation config is refused and not persisted.</summary>
    [Fact]
    public async Task Tool_SecretInOperationConfig_IsRefusedAndNotPersisted()
    {
        var (_, admin, _, _) = await NewTenantAsync();
        var toolId = await admin.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => admin.Tools.SaveDraftVersionAsync(
            toolId, ToolDraft(config: "{\"url\":\"https://x.test\",\"headers\":{\"Authorization\":\"Bearer sk-live-9999\"}}"), default));

        Assert.DoesNotContain("sk-live-9999", ex.Message);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));
    }

    /// <summary>A tool name is unique per tenant (case-insensitively) but can repeat across tenants.</summary>
    [Fact]
    public async Task ToolName_UniquePerTenant()
    {
        var (_, adminA, _, _) = await NewTenantAsync();
        var (_, adminB, _, _) = await NewTenantAsync(foreign: true);
        var name = UniqueToolName();
        await adminA.Tools.CreateToolAsync(new CreateToolRequest(null, name, "d"), default);

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => adminA.Tools.CreateToolAsync(new CreateToolRequest(null, name.ToUpperInvariant(), "d"), default));
        await adminB.Tools.CreateToolAsync(new CreateToolRequest(null, name, "d"), default);
    }

    /// <summary>Tool editing follows the same draft rules, and the published tool version is read back with only a credential pointer.</summary>
    [Fact]
    public async Task Tool_EditAfterPublish_NextDraft_AndOnlyACredentialPointerIsStored()
    {
        var (tenantId, admin, _, _) = await NewTenantAsync();
        var toolId = await admin.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);
        var v1 = await admin.Tools.SaveDraftVersionAsync(toolId, ToolDraft(write: true, scope: "crm-write"), default);
        var checker = ActAs(tenantId, UserFor(tenantId, 6), ApproverCodes);
        await PublishToolAsync(checker, v1);
        var v2 = await admin.Tools.SaveDraftVersionAsync(toolId, ToolDraft(config: "{\"url\":\"https://changed.test\"}"), default);

        Assert.NotEqual(v1, v2);
        var versions = await admin.ToolReader.GetVersionsAsync(tenantId, new[] { v1, v2 }, default);
        var first = versions.Single(v => v.ToolVersionId == v1);
        Assert.Equal(DefinitionStatus.Published, first.Status);
        Assert.Contains("https://example.test", first.OperationConfigJson);
        Assert.Equal("HttpApi", first.CredentialTargetType);
        Assert.Equal("crm-write", first.CredentialScopeName);
        Assert.Equal(ToolSideEffect.Write, first.SideEffect);
        Assert.Equal(checker.UserId, first.PublishedBy);
        Assert.Equal(2, versions.Single(v => v.ToolVersionId == v2).VersionNumber);
        Assert.Equal(0, await ScalarAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'agents' AND (COLUMN_NAME LIKE '%Secret%' OR COLUMN_NAME LIKE '%Password%' OR COLUMN_NAME LIKE '%ApiKey%');"));
    }

    /// <summary>The ambient-caller accessor fails closed when the host has not populated it.</summary>
    [Fact]
    public void CallerAccessor_WithoutHostPopulation_Throws()
    {
        AgentPlatform.AgentCatalog.Infrastructure.Context.CallerContextAccessor.ResetForTesting();
        var accessor = new AgentPlatform.AgentCatalog.Infrastructure.Context.CallerContextAccessor();
        Assert.Throws<InvalidOperationException>(() => accessor.CurrentUserId);
        Assert.Throws<ArgumentException>(() => accessor.SetCurrent(Guid.Empty));
    }
}
