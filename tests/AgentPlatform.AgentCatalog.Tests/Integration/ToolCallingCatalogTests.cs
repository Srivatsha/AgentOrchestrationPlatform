// File: ToolCallingCatalogTests.cs
// The catalog rules added by build-agent-tool-calling, against the REAL SQL Server stores and services:
//   * tool-call caps per agent version (read and write on draft save, returned on every read, validated against
//     the tenant maximum on save AND again on publish, frozen on a Published version);
//   * the tenant maximum (no row means platform defaults; set, read, validated, isolated per tenant);
//   * tool archive (tools.manage, idempotent, 404 for missing or foreign, hidden from lists) and its
//     consequences (refused when added to an agent draft and at agent publish);
//   * the provider-safe tool-name rule at tool publish and at agent publish.
// The tenant maximum is whole-tenant state (one settings row per tenant), so the class holds the fixed Test Settings tenant (and Test Isolation as the other tenant) under their locks for
// each test (SettingsTenantTests); the lock's reset removes the settings row again. The reserved-name test needs a tool with a fixed name, which is unique per tenant and cannot be removed
// once published, so it reuses the published tool of that name when an earlier run left one (see PublishedReservedToolAsync).

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Caps, tenant maximum, tool archive and tool-name rules on real SQL; see the file header.</summary>
public sealed class ToolCallingCatalogTests : SettingsTenantTests
{
    /// <summary>Holds Test Isolation too: the isolation tests need a second tenant whose settings row nobody else touches.</summary>
    protected override bool WithOther => true;

    /// <summary>The held tenant (or another fixed tenant) with an admin, an author and an approver (fixed users), plus the settings service for it.</summary>
    /// <param name="inTenant">The fixed tenant: null for the held Test Settings tenant, or the held Test Isolation tenant for "the other tenant".</param>
    private static async Task<(Guid TenantId, Actor Admin, Actor Author, Actor Approver, TenantAgentSettingsService Settings)> NewTenantAsync(Guid? inTenant = null)
    {
        var tenantId = await TenantAsync(inTenant ?? HeldTenant);
        var adminUser = UserFor(tenantId, 0);
        return (
            tenantId,
            ActAs(tenantId, adminUser, AdminCodes),
            ActAs(tenantId, UserFor(tenantId, 1), AuthorCodes),
            ActAs(tenantId, UserFor(tenantId, 2), ApproverCodes),
            SettingsService());
    }

    /// <summary>Creates an agent and saves a draft with the given caps (null caps use the defaults).</summary>
    private static async Task<(Guid AgentId, Guid VersionId)> DraftAsync(Actor author, int? perResponse, int? perNode, params Guid[] tools)
    {
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("Agent"), "d"), default);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(tools) with { MaxToolCallsPerResponse = perResponse, MaxToolCallsPerNode = perNode }, default);
        return (agentId, versionId);
    }

    // ---------------------------------------------------------------- caps

    /// <summary>A draft saved without caps gets the platform defaults 8 and 32, and every read returns them.</summary>
    [Fact]
    public async Task OmittedCaps_UseThePlatformDefaults_AndEveryReadReturnsThem()
    {
        var (tenantId, _, author, _, _) = await NewTenantAsync();

        var (agentId, versionId) = await DraftAsync(author, null, null);

        var byVersion = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.Equal(8, byVersion!.MaxToolCallsPerResponse);
        Assert.Equal(32, byVersion.MaxToolCallsPerNode);
        var detail = await author.AgentReader.GetAgentAsync(tenantId, agentId, default);
        Assert.Equal(8, detail!.Versions.Single().MaxToolCallsPerResponse);
        Assert.Equal(32, detail.Versions.Single().MaxToolCallsPerNode);
    }

    /// <summary>Supplied caps are stored on the draft, can be changed while it is a Draft, and are returned.</summary>
    [Fact]
    public async Task SuppliedCaps_AreStored_AndEditableOnDraft()
    {
        var (tenantId, admin, author, _, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 20, 200, admin.UserId, default);
        var (agentId, versionId) = await DraftAsync(author, 3, 10);

        Assert.Equal((3, 10), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, versionId, default)));

        var again = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { MaxToolCallsPerResponse = 20, MaxToolCallsPerNode = 150 }, default);
        Assert.Equal(versionId, again);
        Assert.Equal((20, 150), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, versionId, default)));
    }

    /// <summary>Reads the two caps of a version as a tuple.</summary>
    private static (int, int) CapsOf(AgentVersionDefinition? version) => (version!.MaxToolCallsPerResponse, version.MaxToolCallsPerNode);

    /// <summary>An omitted per-node cap never contradicts a supplied per-response cap (it is raised to at least the per-response value).</summary>
    [Fact]
    public async Task OmittedPerNode_IsNeverBelowASuppliedPerResponse()
    {
        var (tenantId, admin, author, _, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 64, 1000, admin.UserId, default);

        var (_, versionId) = await DraftAsync(author, 50, null);

        var version = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.Equal(50, version!.MaxToolCallsPerResponse);
        Assert.True(version.MaxToolCallsPerNode >= 50);
    }

    /// <summary>Out-of-range or misordered caps are a validation error and nothing is saved.</summary>
    [Theory]
    [InlineData(0, 32)]
    [InlineData(65, 100)]
    [InlineData(8, 0)]
    [InlineData(8, 1001)]
    [InlineData(10, 9)]
    [InlineData(-1, -1)]
    public async Task OutOfRangeOrMisorderedCaps_AreRefusedOnSave(int perResponse, int perNode)
    {
        var (tenantId, admin, author, _, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 64, 1000, admin.UserId, default);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), null), default);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(
            agentId, AgentDraft() with { MaxToolCallsPerResponse = perResponse, MaxToolCallsPerNode = perNode }, default));

        Assert.Contains("MaxToolCalls", ex.Message);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", agentId)));
    }

    /// <summary>The boundary values (1/1 and 64/1000, with a tenant maximum that allows them) are accepted.</summary>
    [Fact]
    public async Task BoundaryCaps_AreAccepted()
    {
        var (tenantId, admin, author, _, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 64, 1000, admin.UserId, default);

        var (_, small) = await DraftAsync(author, 1, 1);
        var (_, large) = await DraftAsync(author, 64, 1000);

        Assert.Equal((1, 1), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, small, default)));
        Assert.Equal((64, 1000), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, large, default)));
    }

    /// <summary>With no tenant row the platform defaults ARE the tenant maximum: a draft above 8 per response or 32 per node is refused until the tenant raises it.</summary>
    [Fact]
    public async Task DraftAboveTheTenantMaximum_IsRefused_UntilTheTenantRaisesIt()
    {
        var (tenantId, admin, author, _, settings) = await NewTenantAsync();
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), null), default);
        var draft = AgentDraft() with { MaxToolCallsPerResponse = 9, MaxToolCallsPerNode = 40 };

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, draft, default));
        Assert.Contains("tenant maximum", ex.Message);

        await settings.SetAsync(tenantId, 12, 50, admin.UserId, default);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, draft, default);
        Assert.Equal((9, 40), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, versionId, default)));
    }

    /// <summary>A tenant maximum lower than the platform default also lowers what an omitted cap defaults to.</summary>
    [Fact]
    public async Task OmittedCaps_AreLoweredToTheTenantMaximum()
    {
        var (tenantId, admin, author, _, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 2, 5, admin.UserId, default);

        var (_, versionId) = await DraftAsync(author, null, null);

        Assert.Equal((2, 5), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, versionId, default)));
    }

    /// <summary>Publish validates the caps against the tenant maximum AGAIN: a draft saved under a higher maximum is refused after the tenant lowers it, and stays a Draft.</summary>
    [Fact]
    public async Task Publish_RevalidatesCapsAgainstTheTenantMaximum()
    {
        var (tenantId, admin, author, approver, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 20, 100, admin.UserId, default);
        var (_, versionId) = await DraftAsync(author, 15, 80);
        await settings.SetAsync(tenantId, 5, 100, admin.UserId, default);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishAgentAsync(approver, versionId));
        Assert.Contains("tenant maximum of 5", ex.Message);
        Assert.Equal("Draft", (await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status.ToString());

        await author.Agents.SaveDraftVersionAsync((await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.AgentId, AgentDraft() with { MaxToolCallsPerResponse = 5, MaxToolCallsPerNode = 50 }, default);
        await PublishAgentAsync(approver, versionId);
        Assert.Equal((5, 50), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, versionId, default)));
    }

    /// <summary>A Published version keeps its caps (the publish snapshot) when the tenant maximum later changes, and a newer version can carry different caps without touching it.</summary>
    [Fact]
    public async Task PublishedCaps_AreASnapshot_UnaffectedByLaterSettingsOrVersions()
    {
        var (tenantId, admin, author, approver, settings) = await NewTenantAsync();
        await settings.SetAsync(tenantId, 20, 100, admin.UserId, default);
        var (agentId, v1) = await DraftAsync(author, 12, 60);
        await PublishAgentAsync(approver, v1);

        await settings.SetAsync(tenantId, 2, 4, admin.UserId, default);
        var v2 = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { MaxToolCallsPerResponse = 2, MaxToolCallsPerNode = 4 }, default);
        await PublishAgentAsync(approver, v2);

        Assert.Equal((12, 60), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, v1, default)));
        Assert.Equal((2, 4), CapsOf(await author.AgentReader.GetVersionAsync(tenantId, v2, default)));
        Assert.Equal(50321, (await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            ExecAsync("UPDATE agents.AgentVersions SET MaxToolCallsPerResponse = 1 WHERE AgentVersionId = @V", ("@V", v1)))).Number);
    }

    // ---------------------------------------------------------------- tenant maximum

    /// <summary>With no row the settings read as the platform default and say so; setting a value stores who and when; another tenant is unaffected.</summary>
    [Fact]
    public async Task TenantSettings_DefaultSetReadAndIsolation()
    {
        var (tenantId, admin, _, _, settings) = await NewTenantAsync();
        var (otherTenant, _, _, _, _) = await NewTenantAsync(HeldOtherTenant);

        var before = await settings.GetAsync(tenantId, default);
        Assert.True(before.IsPlatformDefault);
        Assert.Equal((8, 32), (before.MaxToolCallsPerResponse, before.MaxToolCallsPerNode));
        Assert.Null(before.UpdatedAt);

        var stored = await settings.SetAsync(tenantId, 16, 64, admin.UserId, default);
        Assert.False(stored.IsPlatformDefault);
        Assert.Equal((16, 64), (stored.MaxToolCallsPerResponse, stored.MaxToolCallsPerNode));
        Assert.Equal(admin.UserId, stored.UpdatedByUserId);
        Assert.NotNull(stored.UpdatedAt);

        var again = await settings.SetAsync(tenantId, 3, 9, admin.UserId, default);
        Assert.Equal((3, 9), (again.MaxToolCallsPerResponse, again.MaxToolCallsPerNode));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.TenantAgentSettings WHERE TenantId = @T", ("@T", tenantId)));

        Assert.True((await settings.GetAsync(otherTenant, default)).IsPlatformDefault);
    }

    /// <summary>The platform defaults come from configuration (AgentCatalogLimits), and a bad configured value is clamped into range.</summary>
    [Fact]
    public async Task PlatformDefaults_ComeFromConfiguration_AndAreClamped()
    {
        var tenantId = await HeldTenantAsync();
        var configured = new TenantAgentSettingsService(
            new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlTenantAgentSettingsStore(ConnectionString),
            new AgentCatalogLimits { DefaultMaxToolCallsPerResponse = 4, DefaultMaxToolCallsPerNode = 12 },
            NullLogger<TenantAgentSettingsService>.Instance);
        var wild = new AgentCatalogLimits { DefaultMaxToolCallsPerResponse = 500, DefaultMaxToolCallsPerNode = -3 };

        var settings = await configured.GetAsync(tenantId, default);

        Assert.Equal((4, 12), (settings.MaxToolCallsPerResponse, settings.MaxToolCallsPerNode));
        Assert.Equal(new AgentToolCallLimits(64, 64), wild.PlatformDefaults());
    }

    /// <summary>Out-of-range or misordered tenant maximums are a validation error and are not stored.</summary>
    [Theory]
    [InlineData(0, 10)]
    [InlineData(65, 100)]
    [InlineData(5, 1001)]
    [InlineData(10, 5)]
    public async Task TenantSettings_RefuseBadValues(int perResponse, int perNode)
    {
        var (tenantId, admin, _, _, settings) = await NewTenantAsync();

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => settings.SetAsync(tenantId, perResponse, perNode, admin.UserId, default));

        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.TenantAgentSettings WHERE TenantId = @T", ("@T", tenantId)));
    }

    // ---------------------------------------------------------------- tool archive

    /// <summary>Archive needs tools.archive (the Author, holding only tools.manage, is refused), is idempotent, hides the tool from lists, and is a 404 for a missing or other tenant's tool.</summary>
    [Fact]
    public async Task ArchiveTool_Permission_Idempotence_Lists_AndTenantIsolation()
    {
        var (tenantId, admin, author, approver, _) = await NewTenantAsync();
        var (otherTenant, otherAdmin, _, _, _) = await NewTenantAsync(HeldOtherTenant);
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Tools.ArchiveToolAsync(toolId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => author.Tools.ArchiveToolAsync(toolId, default));
        Assert.Single(await author.ToolReader.ListAsync(tenantId, null, default), t => t.ToolId == toolId);

        await admin.Tools.ArchiveToolAsync(toolId, default);
        var archivedAt = await ScalarAsync("SELECT DATEDIFF(SECOND, '2000-01-01', ArchivedAt) FROM agents.Tools WHERE ToolId = @T", ("@T", toolId));
        await admin.Tools.ArchiveToolAsync(toolId, default);
        Assert.Equal(archivedAt, await ScalarAsync("SELECT DATEDIFF(SECOND, '2000-01-01', ArchivedAt) FROM agents.Tools WHERE ToolId = @T", ("@T", toolId)));

        Assert.DoesNotContain(await author.ToolReader.ListAsync(tenantId, null, default), t => t.ToolId == toolId);
        Assert.NotNull(await author.ToolReader.GetToolAsync(tenantId, toolId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => admin.Tools.ArchiveToolAsync(Guid.NewGuid(), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherAdmin.Tools.ArchiveToolAsync(toolId, default));
        Assert.Equal(otherTenant, otherAdmin.TenantId);
    }

    /// <summary>A published tool version of an archived tool reads as archived, and an agent draft cannot add it.</summary>
    [Fact]
    public async Task ArchivedTool_IsRefusedWhenAddedToAnAgentDraft()
    {
        var (tenantId, admin, author, _, _) = await NewTenantAsync();
        var toolVersion = await PublishedToolVersionAsync(author, UniqueToolName());
        var toolId = (await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single().ToolId;
        Assert.False((await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single().IsArchived);
        await admin.Tools.ArchiveToolAsync(toolId, default);
        Assert.True((await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single().IsArchived);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), null), default);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default));

        Assert.Contains("archived", ex.Message);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", agentId)));
    }

    /// <summary>A tool archived AFTER an agent draft pinned it blocks the agent publish; the version stays a Draft.</summary>
    [Fact]
    public async Task ArchivedTool_BlocksAgentPublish()
    {
        var (tenantId, admin, author, approver, _) = await NewTenantAsync();
        var toolVersion = await PublishedToolVersionAsync(author, UniqueToolName());
        var toolId = (await author.ToolReader.GetVersionsAsync(tenantId, new[] { toolVersion }, default)).Single().ToolId;
        var (_, versionId) = await DraftAsync(author, null, null, toolVersion);
        await admin.Tools.ArchiveToolAsync(toolId, default);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishAgentAsync(approver, versionId));

        Assert.Contains("archived", ex.Message);
        Assert.Equal("Draft", (await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.Status.ToString());
    }

    // ---------------------------------------------------------------- tool name rule

    /// <summary>The shared pattern accepts letters, digits, underscore and hyphen up to 64 characters and refuses everything else, including a trailing newline.</summary>
    [Theory]
    [InlineData("a", true)]
    [InlineData("lookup_items-2", true)]
    [InlineData("9starts_with_digit", true)]
    [InlineData("has space", false)]
    [InlineData("dot.name", false)]
    [InlineData("naïve", false)]
    [InlineData("", false)]
    [InlineData("trailing\n", false)]
    public void ToolNameRule_MatchesThePattern(string name, bool expected) => Assert.Equal(expected, ToolNameRule.IsProviderSafe(name));

    /// <summary>The 64-character name is accepted and the 65-character one refused.</summary>
    [Fact]
    public void ToolNameRule_HasA64CharacterLimit()
    {
        Assert.True(ToolNameRule.IsProviderSafe(new string('a', 64)));
        Assert.False(ToolNameRule.IsProviderSafe(new string('a', 65)));
    }

    /// <summary>Publishing a tool version whose tool name no provider accepts (a legacy name) is refused with a clear message, and nothing is published.</summary>
    [Fact]
    public async Task ToolPublish_RefusesAProviderUnsafeName()
    {
        var (tenantId, _, author, approver, _) = await NewTenantAsync();
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "d"), default);
        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        // A legacy row: the old catalog allowed up to 100 characters of anything.
        await ExecAsync("UPDATE agents.Tools SET Name = @N WHERE ToolId = @T", ("@N", "legacy name with spaces"), ("@T", toolId));

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishToolAsync(approver, versionId));

        Assert.Contains(ToolNameRule.Pattern, ex.Message);
        Assert.Equal("Draft", (await author.ToolReader.GetVersionsAsync(tenantId, new[] { versionId }, default)).Single().Status.ToString());

        await ExecAsync("UPDATE agents.Tools SET Name = @N WHERE ToolId = @T", ("@N", UniqueToolName()), ("@T", toolId));
        await PublishToolAsync(approver, versionId);
    }

    /// <summary>Creating a tool still refuses names no provider accepts (the earlier, stricter create rule is unchanged).</summary>
    [Theory]
    [InlineData("has space")]
    [InlineData("dot.name")]
    [InlineData("-leading-hyphen")]
    public async Task ToolCreate_RefusesBadNames(string name)
    {
        var (_, _, author, _, _) = await NewTenantAsync();

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Tools.CreateToolAsync(new CreateToolRequest(null, name, "d"), default));
    }

    /// <summary>
    /// Agent publish refuses a pinned tool whose captured name breaks the pattern. The SQL layer cannot produce such a published tool
    /// any more, so this runs the real writer over a store double that hands the writer's validation such a tool.
    /// </summary>
    [Fact]
    public async Task AgentPublish_RefusesAPinnedToolWithAProviderUnsafeName()
    {
        var tenantId = await HeldTenantAsync();
        var store = new CapturingAgentStore();
        var limits = new AgentCatalogLimits();
        var guard = new CatalogCallerGuard(
            new FixedTenantForTest(tenantId), new FixedCallerForTest(Guid.NewGuid()), new GrantAll(), NullLogger<CatalogCallerGuard>.Instance);
        var writer = new AgentCatalogWriter(store, new AnyProjectForTest(), guard, new CatalogValidation(limits), limits, SettingsService(limits), NullLogger<AgentCatalogWriter>.Instance);

        await writer.PublishVersionAsync(Guid.NewGuid(), "0000000000000001", default);

        var version = new AgentVersionDefinition(
            Guid.NewGuid(), Guid.NewGuid(), null, "a", 1, AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Draft, "x", null, 5, 1000,
            Guid.NewGuid(), null, DateTime.UtcNow, null, new[] { Guid.NewGuid() }, "0000000000000001");
        ToolVersionDefinition Tool(string name, bool archived = false) => new(
            Guid.NewGuid(), Guid.NewGuid(), null, name, "d", 1, AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Published, "HttpApi", "{}", "{}",
            AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.ReadOnly, null, null, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "0000000000000001", archived,
            OperationStatus: "Available", ConnectorHasAvailableOperation: true);

        var bad = Assert.Throws<AgentCatalogValidationException>(() => store.Validate!(version, new[] { Tool("bad name!") }));
        Assert.Contains(ToolNameRule.Pattern, bad.Message);
        store.Validate!(version, new[] { Tool("fine_name") });
        Assert.Throws<AgentCatalogValidationException>(() => store.Validate!(version, new[] { Tool("fine_name", archived: true) }));
    }

    /// <summary>Returns the published version of the tenant's tool with the reserved name, creating and publishing the tool when no run has before (the name is unique per tenant, case-insensitively, and a published tool cannot be removed).</summary>
    /// <param name="author">The tool's author.</param>
    /// <param name="name">The reserved name, in any case.</param>
    /// <returns>A published tool version id.</returns>
    /// <remarks>Steps: 1. Look for a published version of a tool of that name in the author's tenant. 2. If none, create and publish the tool. 3. A conflict means another process created it a moment ago: look again.</remarks>
    private static async Task<Guid> PublishedReservedToolAsync(Actor author, string name)
    {
        const string find = "SELECT TOP 1 CONVERT(NVARCHAR(40), v.ToolVersionId) FROM agents.ToolVersions v JOIN agents.Tools t ON t.ToolId = v.ToolId WHERE t.TenantId = @T AND t.Name = @N AND v.Status = 'Published' ORDER BY v.VersionNumber DESC;";
        var existing = await FirstGuidAsync(find, ("@T", author.TenantId), ("@N", name));
        if (existing is not null)
        {
            return existing.Value;
        }

        try
        {
            return await PublishedToolVersionAsync(author, name);
        }
        catch (AgentCatalogConflictException)
        {
            return (await FirstGuidAsync(find, ("@T", author.TenantId), ("@N", name)))!.Value;
        }
    }

    /// <summary>S9: a tool named submit_result (any case) cannot be pinned by an agent draft, and an agent publish refuses it too (the built-in result tool owns the name).</summary>
    [Theory]
    [InlineData("submit_result")]
    [InlineData("Submit_Result")]
    public async Task ReservedResultToolName_IsRefusedAtAgentDraftSaveAndPublish(string name)
    {
        var (_, _, author, _, _) = await NewTenantAsync();
        var toolVersion = await PublishedReservedToolAsync(author, name);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), null), default);
        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default));
        Assert.Equal("TOOL_NAME_RESERVED", ex.Code);

        var tenantId = await HeldTenantAsync();
        var store = new CapturingAgentStore();
        var limits = new AgentCatalogLimits();
        var guard = new CatalogCallerGuard(
            new FixedTenantForTest(tenantId), new FixedCallerForTest(Guid.NewGuid()), new GrantAll(), NullLogger<CatalogCallerGuard>.Instance);
        var writer = new AgentCatalogWriter(store, new AnyProjectForTest(), guard, new CatalogValidation(limits), limits, SettingsService(limits), NullLogger<AgentCatalogWriter>.Instance);
        await writer.PublishVersionAsync(Guid.NewGuid(), "0000000000000001", default);
        var version = new AgentVersionDefinition(
            Guid.NewGuid(), Guid.NewGuid(), null, "a", 1, AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Draft, "x", null, 5, 1000,
            Guid.NewGuid(), null, DateTime.UtcNow, null, new[] { Guid.NewGuid() }, "0000000000000001");
        var pinned = new ToolVersionDefinition(
            Guid.NewGuid(), Guid.NewGuid(), null, name, "d", 1, AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Published, "HttpApi", "{}", "{}",
            AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.ReadOnly, null, null, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "0000000000000001", false,
            OperationStatus: "Available", ConnectorHasAvailableOperation: true);
        var refused = Assert.Throws<AgentCatalogValidationException>(() => store.Validate!(version, new[] { pinned }));
        Assert.Equal("TOOL_NAME_RESERVED", refused.Code);
    }

    /// <summary>A store double that only captures the validation callback the writer hands to PublishAsync.</summary>
    private sealed class CapturingAgentStore : IAgentCatalogStore
    {
        /// <summary>The validation callback the writer supplied.</summary>
        public Action<AgentVersionDefinition, IReadOnlyList<ToolVersionDefinition>>? Validate { get; private set; }

        /// <summary>Captures the callback and does nothing else.</summary>
        public Task PublishAsync(Guid tenantId, Guid agentVersionId, Guid publisherUserId, byte[] expectedRowVersion,
            Action<AgentVersionDefinition, IReadOnlyList<ToolVersionDefinition>> validate, CancellationToken cancellationToken)
        {
            Validate = validate;
            return Task.CompletedTask;
        }

        /// <summary>No version is known, so the writer treats the agent as having no intended tools.</summary>
        public Task<AgentVersionDefinition?> FindVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken) => Task.FromResult<AgentVersionDefinition?>(null);

        /// <summary>Never reached when no version is known.</summary>
        public Task<IReadOnlyList<IntendedTool>> FindIntendedToolsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<IntendedTool>>(Array.Empty<IntendedTool>());

        /// <summary>Not used by these tests.</summary>
        public Task AddTemplateToolsAsync(Guid tenantId, Guid agentId, IReadOnlyCollection<Guid> toolIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CatalogPage<AgentSummary>> ListPageAsync(Guid tenantId, Guid? projectId, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgentDetail?> FindAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid> InsertAgentAsync(Guid tenantId, Guid ownerUserId, CreateAgentRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid> SaveDraftAsync(Guid tenantId, Guid agentId, Guid authorUserId, AgentDraft draft, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ArchiveAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UpdateAgentAsync(Guid tenantId, Guid agentId, string? name, string? description, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AddDelegateAsync(Guid tenantId, Guid agentVersionId, Guid delegateVersionId, Guid authorUserId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RemoveDelegateAsync(Guid tenantId, Guid agentVersionId, Guid delegateVersionId, Guid authorUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FixedTenantForTest : AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor
    {
        /// <summary>Creates the accessor.</summary>
        public FixedTenantForTest(Guid tenantId) => Current = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId);

        public AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId Current { get; }
    }

    private sealed class FixedCallerForTest : ICallerContextAccessor
    {
        /// <summary>Creates the accessor.</summary>
        public FixedCallerForTest(Guid userId) => CurrentUserId = userId;

        public Guid CurrentUserId { get; }
    }

    private sealed class GrantAll : IPermissionChecker
    {
        /// <summary>Grants every permission.</summary>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(true);
    }

    private sealed class AnyProjectForTest : IProjectValidator
    {
        /// <summary>Accepts every project.</summary>
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(true);
    }
}
