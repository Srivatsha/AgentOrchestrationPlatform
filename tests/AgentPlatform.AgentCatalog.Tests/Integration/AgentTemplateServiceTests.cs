// File: AgentTemplateServiceTests.cs
// Real-database tests of the starter agent templates mechanism (build-starter-agents phase 1): the real embedded template loader, the real
// SqlRegisteredEngineSource (availability), the real catalog stores and writers, over the migrated test database. Proves:
//   * "use" copies a template into the tenant as a DRAFT agent with the template's schemas, limits and instructions, and never publishes;
//   * the generic read_document tool is created as a draft tool, or reused (never duplicated) and pinned once published;
//   * Planned templates (engines not registered) are refused with the missing engines named, and nothing is created;
//   * tenant isolation, project scoping and a foreign project id; bad overrides leave nothing behind;
//   * a caller without tools.manage still gets the agent draft, with the missing tool reported;
//   * publishing a copy still follows the existing maker-checker and permission rules.
// Availability with a stand-in engine source is covered where the real database cannot be made to lack an engine.
// The tests share the fixed Test Main tenant (Acme Corp is the foreign one). The template service decides from the tools it can SEE, so each test works through its own view of the tool
// catalog (ScopedToolCatalog: its tools are stored under a unique "tst-" prefix and only they are visible), and counts what its own world created (agents by the ids the recorder saw,
// tools by the prefix) instead of counting the tenant.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Template copy behaviour over the real catalog; see the file header.</summary>
public sealed class AgentTemplateServiceTests
{
    private readonly ToolScope _scope = new();

    private readonly CatalogRecorder _recorder = CatalogRecorder.ForWorld();

    /// <summary>An engine source that reports no engine registered (to prove a template is Planned until its engines exist).</summary>
    private sealed class NoEngines : IRegisteredEngineSource
    {
        /// <summary>Returns an empty registration.</summary>
        /// <param name="cancellationToken">Ignored.</param>
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>()));
    }

    /// <summary>An engine source that reports only the Documents engine, so the Relational, Files and Browser engines are missing whatever the shared database holds.</summary>
    private sealed class DocumentsOnly : IRegisteredEngineSource
    {
        /// <summary>Returns a registration holding only Documents.</summary>
        /// <param name="cancellationToken">Ignored.</param>
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>> { ["Documents"] = new HashSet<string> { "generic" } }));
    }

    /// <summary>The request every test uses unless it needs the template's own default name: a unique "tst-" agent name, so a copy that gets published carries the cleanup prefix.</summary>
    private UseAgentTemplateRequest Defaults => new(FixedTestData.UniqueName("tpl"), null, "standard");

    /// <summary>Takes a fixed tenant (Test Main, or Acme Corp when foreign), a fixed author and the world's scoped actor and template service.</summary>
    /// <param name="inTenant">A fixed tenant: null for Test Main, Acme Corp for the foreign world (drafts only, removed by id when the test process ends), or Test Settings when the caller holds its lock (the tenant maximum test).</param>
    /// <returns>The tenant, the author, the author's actor and the template service.</returns>
    /// <remarks>Steps: 1. Take the tenant and arrange the Documents operation. 2. Build the actor and the service over the world's recorder and tool scope.</remarks>
    private async Task<(Guid Tenant, Guid Author, Actor AuthorActor, AgentTemplateService Templates)> WorldAsync(Guid? inTenant = null)
    {
        var tenant = await TenantAsync(inTenant);
        await EnsureDocumentsReadOperationAsync();
        var author = UserFor(tenant, 0);
        return (tenant, author, ActAs(tenant, author, AuthorCodes, recorder: _recorder, scope: _scope), TemplatesFor(tenant, author, AuthorCodes, recorder: _recorder, scope: _scope));
    }

    /// <summary>How many agents of this world exist in the tenant (counted in the database by the ids the world's writer returned).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count.</returns>
    private Task<long> AgentCountAsync(Guid tenant) => WorldCountAsync("agents.Agents", "AgentId", tenant);

    /// <summary>How many tools of this world exist in the tenant (counted in the database by the world's unique name prefix).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count.</returns>
    private Task<long> ToolCountAsync(Guid tenant) =>
        ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T AND Name LIKE @P;", ("@T", tenant), ("@P", _scope.Prefix + "%"));

    /// <summary>How many Published agent versions the agents of this world have (counted in the database by the ids the world's writer returned).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count (zero when the world created no agent).</returns>
    private async Task<long> PublishedWorldVersionsAsync(Guid tenant)
    {
        var ids = _recorder.AgentIds;
        return ids.Count == 0
            ? 0
            : await ScalarAsync($"SELECT COUNT(*) FROM agents.AgentVersions v JOIN agents.Agents a ON a.AgentId = v.AgentId WHERE a.TenantId = @T AND v.Status = 'Published' AND a.AgentId IN ({string.Join(",", ids.Select(i => $"'{i:D}'"))});", ("@T", tenant));
    }

    /// <summary>Counts the rows of a table whose id column is one of the agent ids this world created.</summary>
    /// <param name="table">"agents.Agents".</param>
    /// <param name="column">The id column.</param>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count (zero when the world created no agent).</returns>
    private async Task<long> WorldCountAsync(string table, string column, Guid tenant)
    {
        var ids = _recorder.AgentIds;
        return ids.Count == 0
            ? 0
            : await ScalarAsync($"SELECT COUNT(*) FROM {table} WHERE TenantId = @T AND {column} IN ({string.Join(",", ids.Select(i => $"'{i:D}'"))});", ("@T", tenant));
    }

    /// <summary>The list uses the real engine source: the extractor is Available (Documents registered), the engine-needing templates are Planned and name what is missing.</summary>
    [Fact]
    public async Task List_DerivesStatusFromTheRealRegisteredEngines()
    {
        var (_, _, _, templates) = await WorldAsync();
        var list = await templates.ListAsync(default);
        Assert.Equal(6, list.Count);
        Assert.All(new[] { "document-extractor", "validator", "classifier-router", "summarizer-reporter" },
            id => Assert.Equal(AgentTemplateStatus.Available, list.Single(t => t.TemplateId == id).Status));
        // Phase 2: Data Fetcher and Web Navigator are real templates. Their status is derived from the SAME source the service uses (Relational is merged; Browser registers when a Runner with the engine
        // has written the connector), so the expectation follows the registered engines instead of a hard-coded value.
        var registered = await new SqlRegisteredEngineSource(ConnectionString).GetAsync(default);
        var fetcher = list.Single(t => t.TemplateId == "data-fetcher");
        Assert.Equal(registered.IsEngineAvailable("Relational") ? AgentTemplateStatus.Available : AgentTemplateStatus.Planned, fetcher.Status);
        Assert.Equal(registered.IsEngineAvailable("Relational") ? Array.Empty<string>() : new[] { "Relational" }, fetcher.MissingEngines);
        Assert.Equal("Relational", fetcher.ConnectionTools!.Engine);
        Assert.True(fetcher.ConnectionTools.AllRead);
        var navigator = list.Single(t => t.TemplateId == "web-navigator");
        Assert.Equal(registered.IsEngineAvailable("Browser") ? AgentTemplateStatus.Available : AgentTemplateStatus.Planned, navigator.Status);
        Assert.Equal(registered.IsEngineAvailable("Browser") ? Array.Empty<string>() : new[] { "Browser" }, navigator.MissingEngines);
        Assert.Equal(8, navigator.ConnectionTools!.Operations.Count);
        Assert.True(navigator.ConnectionTools.SecureTextOptional);

        var extractor = list.Single(t => t.TemplateId == "document-extractor");
        Assert.Equal(new[] { "read_document" }, extractor.ToolNames);
        Assert.Contains(extractor.InputSummary, s => s.StartsWith("documentRef", StringComparison.Ordinal));
        Assert.Contains("vendorName: string", extractor.OutputSummary);
    }

    /// <summary>With no engine registered even the extractor is Planned; the model-only templates stay Available (availability is derived, not hardcoded).</summary>
    [Fact]
    public async Task List_WithNoEngines_OnlyTheModelOnlyTemplatesAreAvailable()
    {
        var tenant = await MainTenantAsync();
        var user = FixedUser(6);
        var templates = TemplatesFor(tenant, user, AuthorCodes, new NoEngines(), recorder: _recorder, scope: _scope);
        var list = await templates.ListAsync(default);
        Assert.Equal(
            new[] { "classifier-router", "summarizer-reporter", "validator" },
            list.Where(t => t.Status == AgentTemplateStatus.Available).Select(t => t.TemplateId).OrderBy(x => x).ToArray());
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => templates.UseAsync("document-extractor", Defaults, default));
        Assert.Equal(0, await AgentCountAsync(tenant));
    }

    /// <summary>Using the extractor creates a Draft agent with the template's contract, limits and instructions, a draft read_document tool, and never publishes.</summary>
    [Fact]
    public async Task Use_Extractor_CreatesADraftAgentWithTheTemplateContent_AndADraftTool()
    {
        var (tenant, author, actor, templates) = await WorldAsync();
        var template = AgentTemplateLoader.Find("document-extractor")!;
        var result = await templates.UseAsync("document-extractor", new UseAgentTemplateRequest(null, null, "standard"), default);

        Assert.Equal("document-extractor", result.TemplateId);
        Assert.Equal(1, result.TemplateVersion);
        var detail = (await actor.AgentReader.GetAgentAsync(tenant, result.AgentId, default))!;
        Assert.Equal("Document Extractor", detail.Agent.Name);
        Assert.Contains("Created from template document-extractor version 1.", detail.Agent.Description);
        Assert.Equal(author, detail.Agent.OwnerUserId);
        var version = Assert.Single(detail.Versions);
        Assert.Equal(result.DraftVersionId, version.AgentVersionId);
        Assert.Equal(DefinitionStatus.Draft, version.Status);
        Assert.Null(version.PublishedBy);
        Assert.Equal(author, version.AuthoredBy);
        Assert.Equal(template.Instructions, version.SystemInstructions);
        Assert.Equal("standard", version.ModelAlias);
        Assert.Equal(template.Limits.MaxIterations, version.MaxIterations);
        Assert.Equal(template.Limits.MaxContextTokens, version.MaxContextTokens);
        Assert.Equal(template.Limits.MaxToolCallsPerResponse, version.MaxToolCallsPerResponse);
        Assert.Equal(template.Limits.MaxToolCallsPerNode, version.MaxToolCallsPerNode);
        Assert.True(Json.Same(template.InputSchemaJson!, version.InputSchemaJson!));
        Assert.True(Json.Same(template.OutputSchemaJson!, version.OutputSchemaJson!));

        var tool = Assert.Single(result.Tools);
        Assert.Equal(("read_document", "Created", false), (tool.ToolName, tool.Outcome, tool.Pinned));
        Assert.Empty(version.ToolVersionIds);
        var toolVersion = Assert.Single(await actor.ToolReader.GetVersionsAsync(tenant, new[] { tool.ToolVersionId!.Value }, default));
        Assert.Equal(DefinitionStatus.Draft, toolVersion.Status);
        Assert.Equal("Documents", toolVersion.ConnectorType);
        Assert.Equal("read_document", toolVersion.EffectiveOperationKey);
        Assert.Equal(ToolSideEffect.ReadOnly, toolVersion.SideEffect);
        Assert.Null(toolVersion.CredentialScopeName);
        Assert.Null(toolVersion.ProjectId);
        Assert.StartsWith("Publish these tools first: read_document", result.NextSteps[0], StringComparison.Ordinal);
        Assert.Equal(0, await PublishedWorldVersionsAsync(tenant));
    }

    /// <summary>Once the tenant's read_document tool is published, a second copy reuses it (no duplicate tool) and pins its published version.</summary>
    [Fact]
    public async Task Use_Extractor_ReusesAPublishedToolAndPinsIt()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var first = await templates.UseAsync("document-extractor", Defaults, default);
        var approver = ActAs(tenant, UserFor(tenant, 6), ApproverCodes);
        await PublishToolAsync(approver, first.Tools[0].ToolVersionId!.Value);

        var second = await templates.UseAsync("document-extractor", Defaults with { Name = FixedTestData.UniqueName("second-extractor") }, default);
        var tool = Assert.Single(second.Tools);
        Assert.Equal(("Reused", true), (tool.Outcome, tool.Pinned));
        Assert.Equal(first.Tools[0].ToolId, tool.ToolId);
        var version = (await actor.AgentReader.GetVersionAsync(tenant, second.DraftVersionId, default))!;
        Assert.Equal(new[] { first.Tools[0].ToolVersionId!.Value }, version.ToolVersionIds);
        Assert.DoesNotContain(second.NextSteps, s => s.Contains("Publish these tools first", StringComparison.Ordinal));
        Assert.Equal(1, await ToolCountAsync(tenant));
    }

    /// <summary>A second copy while the tool is still a draft reuses the draft tool (no duplicate) and reports that it is not pinned yet.</summary>
    [Fact]
    public async Task Use_Extractor_WhileTheToolIsStillDraft_ReusesItWithoutPinning()
    {
        var (tenant, _, _, templates) = await WorldAsync();
        var first = await templates.UseAsync("document-extractor", Defaults, default);
        var second = await templates.UseAsync("document-extractor", Defaults with { Name = FixedTestData.UniqueName("another") }, default);
        Assert.Equal(("Reused", false), (second.Tools[0].Outcome, second.Tools[0].Pinned));
        Assert.Equal(first.Tools[0].ToolId, second.Tools[0].ToolId);
        Assert.Equal(1, await ToolCountAsync(tenant));
    }

    /// <summary>Model-only templates copy with no tool at all.</summary>
    [Theory]
    [InlineData("validator")]
    [InlineData("classifier-router")]
    [InlineData("summarizer-reporter")]
    public async Task Use_ModelOnlyTemplate_CreatesADraftAgentWithNoTools(string id)
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var template = AgentTemplateLoader.Find(id)!;
        var result = await templates.UseAsync(id, Defaults, default);
        Assert.Empty(result.Tools);
        var version = (await actor.AgentReader.GetVersionAsync(tenant, result.DraftVersionId, default))!;
        Assert.Equal(DefinitionStatus.Draft, version.Status);
        Assert.Empty(version.ToolVersionIds);
        Assert.Equal(template.Instructions, version.SystemInstructions);
        Assert.True(Json.Same(template.OutputSchemaJson!, version.OutputSchemaJson!));
        Assert.Equal(0, await ToolCountAsync(tenant));
    }

    /// <summary>A Planned template is refused naming the missing engines, and nothing is created.</summary>
    [Theory]
    [InlineData("data-fetcher", "Relational")]
    public async Task Use_PlannedTemplate_IsRefusedAndCreatesNothing(string id, string missingEngine)
    {
        // arranged with a stand-in source (only Documents registered) so that the missing engines do not depend on which Runners registered Relational, Files or Browser in the shared database
        var tenant = await MainTenantAsync();
        var user = FixedUser(6);
        var templates = TemplatesFor(tenant, user, AuthorCodes, new DocumentsOnly(), recorder: _recorder, scope: _scope);
        var ex = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => templates.UseAsync(id, Defaults, default));
        Assert.Contains(missingEngine, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Files", ex.Message, StringComparison.Ordinal); // phase 2: the Files engine is not required
        Assert.Contains("Planned", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, await AgentCountAsync(tenant));
    }

    /// <summary>With no Browser engine registered (a stand-in source, so the test does not depend on the database state) the web navigator is Planned and refused naming the Browser engine; nothing is created.</summary>
    [Fact]
    public async Task Use_WebNavigatorWithoutTheBrowserEngine_IsRefusedAndCreatesNothing()
    {
        var tenant = await MainTenantAsync();
        var user = FixedUser(6);
        var templates = TemplatesFor(tenant, user, AuthorCodes, new NoEngines(), recorder: _recorder, scope: _scope);
        var ex = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => templates.UseAsync("web-navigator", Defaults, default));
        Assert.Contains("Browser", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Planned", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, await AgentCountAsync(tenant));
    }

    /// <summary>An unknown template id is not found (the same exception a missing item raises).</summary>
    [Fact]
    public async Task UnknownTemplate_IsNotFound()
    {
        var (_, _, _, templates) = await WorldAsync();
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => templates.GetAsync("nope", default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => templates.UseAsync("nope", Defaults, default));
    }

    /// <summary>Detail returns everything a preview needs: instructions, both schemas, limits and the tool's schema.</summary>
    [Fact]
    public async Task Get_ReturnsTheFullPreview()
    {
        var (_, _, _, templates) = await WorldAsync();
        var detail = await templates.GetAsync("document-extractor", default);
        Assert.False(string.IsNullOrWhiteSpace(detail.Instructions));
        Assert.NotNull(detail.InputSchemaJson);
        Assert.NotNull(detail.OutputSchemaJson);
        Assert.Equal("read_document", Assert.Single(detail.Tools).ToolName);
        Assert.Equal(AgentTemplateStatus.Available, detail.Summary.Status);
        var fetcher = await templates.GetAsync("data-fetcher", default);
        Assert.False(string.IsNullOrWhiteSpace(fetcher.Instructions));
        Assert.NotNull(fetcher.ExampleInputJson);
        Assert.Equal(new[] { "Relational" }, fetcher.Summary.RequiredEngines);
        Assert.NotNull(fetcher.Summary.ConnectionTools);
    }

    /// <summary>Another tenant cannot see the copy; a project in the caller's tenant works and scopes the agent; a foreign project id is refused with nothing created.</summary>
    [Fact]
    public async Task Isolation_CopyIsTenantOwned_ProjectIsValidatedInTheCallersTenant()
    {
        var (tenant, author, actor, templates) = await WorldAsync();
        var result = await templates.UseAsync("validator", Defaults, default);

        var other = await OtherTenantAsync();
        var outsider = ActAs(other, ForeignUser, AdminCodes);
        Assert.Null(await outsider.AgentReader.GetAgentAsync(other, result.AgentId, default));
        Assert.Null(await outsider.AgentReader.GetVersionAsync(other, result.DraftVersionId, default));
        Assert.DoesNotContain(await outsider.AgentReader.ListAsync(other, null, default), a => a.AgentId == result.AgentId);

        var project = await CreateProjectAsync(tenant, author);
        var scoped = await templates.UseAsync("validator", Defaults with { Name = FixedTestData.UniqueName("scoped-validator"), ProjectId = project }, default);
        Assert.Equal(project, (await actor.AgentReader.GetAgentAsync(tenant, scoped.AgentId, default))!.Agent.ProjectId);

        var foreignProject = await CreateProjectAsync(other, ForeignUser);
        var before = await AgentCountAsync(tenant);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => templates.UseAsync("validator", Defaults with { ProjectId = foreignProject }, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => templates.UseAsync("validator", Defaults with { ProjectId = Guid.NewGuid() }, default));
        Assert.Equal(before, await AgentCountAsync(tenant));
        Assert.Equal(0, await AgentCountAsync(other));
    }

    /// <summary>The tool a copy creates in one tenant is invisible to another tenant, which makes its own.</summary>
    [Fact]
    public async Task Isolation_ToolsAreNotSharedBetweenTenants()
    {
        var (tenantA, _, _, templatesA) = await WorldAsync();
        var (tenantB, _, _, templatesB) = await WorldAsync(FixedTestData.AcmeCorp);
        var a = await templatesA.UseAsync("document-extractor", Defaults, default);
        var b = await templatesB.UseAsync("document-extractor", Defaults, default);
        Assert.Equal("Created", b.Tools[0].Outcome);
        Assert.NotEqual(a.Tools[0].ToolId, b.Tools[0].ToolId);
        Assert.Equal(1, await ToolCountAsync(tenantA));
        Assert.Equal(1, await ToolCountAsync(tenantB));
    }

    /// <summary>Valid overrides are applied; invalid ones (unknown alias, limit above the catalog bound) are refused before anything is written.</summary>
    [Fact]
    public async Task Overrides_AreValidatedBeforeAnythingIsWritten()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var routerName = FixedTestData.UniqueName("ticket-router");
        var ok = await templates.UseAsync("classifier-router", Defaults with { Name = routerName, MaxIterations = 2, MaxContextTokens = 9000, MaxToolCallsPerResponse = 1, MaxToolCallsPerNode = 3 }, default);
        var version = (await actor.AgentReader.GetVersionAsync(tenant, ok.DraftVersionId, default))!;
        Assert.Equal((2, 9000, 1, 3), (version.MaxIterations, version.MaxContextTokens, version.MaxToolCallsPerResponse, version.MaxToolCallsPerNode));
        Assert.Equal(routerName, (await actor.AgentReader.GetAgentAsync(tenant, ok.AgentId, default))!.Agent.Name);

        var before = await AgentCountAsync(tenant);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync("classifier-router", Defaults with { ModelAlias = "not-an-alias" }, default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync("classifier-router", Defaults with { MaxIterations = 5000 }, default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync("classifier-router", Defaults with { Name = new string('x', 201) }, default));
        Assert.Equal(before, await AgentCountAsync(tenant));
    }

    /// <summary>Template tool-call defaults are lowered to the tenant's maximum instead of failing the copy.</summary>
    [Fact]
    public async Task TemplateDefaults_AreLoweredToTheTenantMaximum()
    {
        // The tenant maximum is whole-tenant state: hold Test Settings (its reset removes the settings row again).
        await using var settings = await HoldSecondTenantAsync();
        var (tenant, author, actor, templates) = await WorldAsync(FixedTestData.TestSettings);
        await SettingsService().SetAsync(tenant, 1, 2, author, default);
        var result = await templates.UseAsync("document-extractor", Defaults, default);
        var version = (await actor.AgentReader.GetVersionAsync(tenant, result.DraftVersionId, default))!;
        Assert.Equal((1, 2), (version.MaxToolCallsPerResponse, version.MaxToolCallsPerNode));
    }

    /// <summary>A caller who may manage agents but not tools still gets the agent draft; the missing tool is reported with what to do.</summary>
    [Fact]
    public async Task CallerWithoutToolsManage_GetsTheDraftAndANotCreatedTool()
    {
        var (tenant, _, _, _) = await WorldAsync();
        var user = FixedUser(6);
        var codes = new[] { "agents.view", "agents.manage" };
        var templates = TemplatesFor(tenant, user, codes, recorder: _recorder, scope: _scope);
        var result = await templates.UseAsync("document-extractor", Defaults, default);
        var tool = Assert.Single(result.Tools);
        Assert.Equal(("NotCreated", false), (tool.Outcome, tool.Pinned));
        Assert.Null(tool.ToolId);
        Assert.Equal(1, await AgentCountAsync(tenant));
        Assert.Contains(result.NextSteps, s => s.Contains("manage tools", StringComparison.Ordinal));
    }

    /// <summary>Using a template needs agents.manage; listing needs agents.view.</summary>
    [Fact]
    public async Task Permissions_UseNeedsManage_ListNeedsView()
    {
        var tenant = await MainTenantAsync();
        var viewer = TemplatesFor(tenant, UserFor(tenant, 6), new[] { "agents.view" }, recorder: _recorder, scope: _scope);
        Assert.Equal(6, (await viewer.ListAsync(default)).Count);
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.UseAsync("validator", Defaults, default));
        var nobody = TemplatesFor(tenant, UserFor(tenant, 7), Array.Empty<string>(), recorder: _recorder, scope: _scope);
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => nobody.ListAsync(default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => nobody.GetAsync("validator", default));
        Assert.Equal(0, await AgentCountAsync(tenant));
    }

    /// <summary>Publishing a copy follows the existing rules: the copy is a draft until someone with agents.publish publishes it, a reader of the draft cannot, and a copy that gained a
    /// Write tool cannot be published by its own author (maker-checker) but can by a different person.</summary>
    [Fact]
    public async Task PublishingACopy_StillFollowsMakerChecker()
    {
        var (tenant, _, _, _) = await WorldAsync();
        var admin = ActAs(tenant, UserFor(tenant, 6), AdminCodes);
        var templates = TemplatesFor(tenant, admin.UserId, AdminCodes, recorder: _recorder, scope: _scope);
        var first = await templates.UseAsync("document-extractor", Defaults, default);
        var approver = ActAs(tenant, UserFor(tenant, 7), ApproverCodes);
        await PublishToolAsync(approver, first.Tools[0].ToolVersionId!.Value);
        var copy = await templates.UseAsync("document-extractor", Defaults with { Name = FixedTestData.UniqueName("extractor-with-writer") }, default);
        var documentsTool = copy.Tools[0].ToolVersionId!.Value;

        // An author who only holds agents.manage cannot publish at all.
        var author = ActAs(tenant, UserFor(tenant, 8), AuthorCodes);
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => PublishAgentAsync(author, copy.DraftVersionId));

        // The author adds a Write tool to the copy: now its own author may not publish it.
        var writeTool = await PublishedToolVersionAsync(admin, UniqueToolName(), ToolDraft(write: true), approver);
        var current = (await admin.AgentReader.GetVersionAsync(tenant, copy.DraftVersionId, default))!;
        await admin.Agents.SaveDraftVersionAsync(
            copy.AgentId,
            new AgentDraft(current.SystemInstructions, current.ModelAlias, current.MaxIterations, current.MaxContextTokens, new[] { documentsTool, writeTool },
                current.MaxToolCallsPerResponse, current.MaxToolCallsPerNode, current.InputSchemaJson, current.OutputSchemaJson), default);
        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(admin, copy.DraftVersionId));
        await PublishAgentAsync(approver, copy.DraftVersionId);
        var published = (await admin.AgentReader.GetVersionAsync(tenant, copy.DraftVersionId, default))!;
        Assert.Equal(DefinitionStatus.Published, published.Status);
        Assert.Equal(approver.UserId, published.PublishedBy);

        // The plain copy (read-only tool, no credential scope) needs no checker under the existing rule: nothing is added or removed by the template path.
        var plain = await templates.UseAsync("validator", Defaults with { Name = FixedTestData.UniqueName("plain-validator") }, default);
        await PublishAgentAsync(admin, plain.DraftVersionId);
        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(tenant, plain.DraftVersionId, default))!.Status);
    }

    /// <summary>An engine source that reports every engine a template can name as registered.</summary>
    private sealed class AllEngines : IRegisteredEngineSource
    {
        /// <summary>Returns a registration holding Relational, Files, Browser and Documents.</summary>
        /// <param name="cancellationToken">Ignored.</param>
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>
            {
                ["Relational"] = new HashSet<string> { "generic" },
                ["Files"] = new HashSet<string> { "generic" },
                ["Browser"] = new HashSet<string> { "generic" },
                ["Documents"] = new HashSet<string> { "generic" },
            }));
    }

    /// <summary>A tool writer that loses a name race once: the first create first lets another caller take the same name, then makes the real, conflicting call.</summary>
    private sealed class RacingToolWriter : IToolCatalogWriter
    {
        private readonly IToolCatalogWriter _inner;
        private int _created;

        /// <summary>Wraps the real writer.</summary>
        /// <param name="inner">The real tool writer.</param>
        public RacingToolWriter(IToolCatalogWriter inner) => _inner = inner;

        /// <summary>Steps: on the first call create the same-named tool through the real writer, then call it again so the real unique rule raises the conflict; later calls pass through.</summary>
        /// <param name="request">The create request.</param>
        /// <param name="cancellationToken">Cancels the work.</param>
        public async Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _created) == 1)
            {
                await _inner.CreateToolAsync(request, cancellationToken);
            }

            return await _inner.CreateToolAsync(request, cancellationToken);
        }

        /// <inheritdoc />
        public Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken) => _inner.SaveDraftVersionAsync(toolId, draft, cancellationToken);

        /// <inheritdoc />
        public Task PublishVersionAsync(Guid toolVersionId, string? expectedRowVersion, CancellationToken cancellationToken) => _inner.PublishVersionAsync(toolVersionId, expectedRowVersion, cancellationToken);

        /// <inheritdoc />
        public Task ArchiveToolAsync(Guid toolId, CancellationToken cancellationToken) => _inner.ArchiveToolAsync(toolId, cancellationToken);

        /// <inheritdoc />
        public Task UnarchiveToolAsync(Guid toolId, CancellationToken cancellationToken) => _inner.UnarchiveToolAsync(toolId, cancellationToken);
    }

    /// <summary>Creates a published read_document tool in a project (a Documents, read-only draft published by an approver).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="author">The tool's author.</param>
    /// <param name="projectId">The project that owns the tool.</param>
    /// <returns>The tool id.</returns>
    private static async Task<Guid> ProjectDocumentToolAsync(Guid tenant, Actor author, Guid projectId)
    {
        var tool = AgentTemplateLoader.Find("document-extractor")!.MinimumTools[0];
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(projectId, "read_document", "A project read_document tool."), default);
        var versionId = await author.Tools.SaveDraftVersionAsync(
            toolId, new ToolDraft("Documents", "{}", tool.InputSchemaJson, ToolSideEffect.ReadOnly, null, null, "read_document"), default);
        await PublishToolAsync(ActAs(tenant, UserFor(tenant, 0), ApproverCodes), versionId);
        return toolId;
    }

    /// <summary>S1: a published read_document tool in a project the copy is not in is neither reused nor leaked by a tenant-wide copy; the same tool inside the agent's own project is reused.</summary>
    [Fact]
    public async Task Use_TenantWideCopy_NeverReusesAToolOfAnotherProject_ButReusesOneOfItsOwnProject()
    {
        var (tenant, author, actor, templates) = await WorldAsync();
        var project = await CreateProjectAsync(tenant, author);
        var projectTool = await ProjectDocumentToolAsync(tenant, actor, project);

        var wide = await templates.UseAsync("document-extractor", Defaults, default);
        var created = Assert.Single(wide.Tools);
        Assert.NotEqual(projectTool, created.ToolId);
        Assert.Equal(("read_document_2", "Created", false), (created.ToolName, created.Outcome, created.Pinned));

        var scoped = await templates.UseAsync("document-extractor", Defaults with { Name = FixedTestData.UniqueName("project-extractor"), ProjectId = project }, default);
        var reused = Assert.Single(scoped.Tools);
        Assert.Equal(("Reused", true, projectTool), (reused.Outcome, reused.Pinned, reused.ToolId!.Value));
    }

    /// <summary>S2: a taken tool name (an archived tool still holds it) is skipped, so the copy gets the next suffix instead of a unique-name failure.</summary>
    [Fact]
    public async Task Use_NameHeldByAnArchivedTool_GetsTheNextSuffix()
    {
        var (tenant, _, _, templates) = await WorldAsync();
        var admin = ActAs(tenant, UserFor(tenant, 6), AdminCodes);
        var first = await templates.UseAsync("document-extractor", Defaults, default);
        await admin.Tools.ArchiveToolAsync(first.Tools[0].ToolId!.Value, default);

        var second = await templates.UseAsync("document-extractor", Defaults with { Name = FixedTestData.UniqueName("after-archive") }, default);
        Assert.Equal(("read_document_2", "Created"), (second.Tools[0].ToolName, second.Tools[0].Outcome));
        Assert.NotEqual(first.Tools[0].ToolId, second.Tools[0].ToolId);
    }

    /// <summary>S2: when a concurrent use takes the free name between the read and the create, the copy retries once with the next suffix and succeeds.</summary>
    [Fact]
    public async Task Use_LosingTheToolNameRace_RetriesOnceWithTheNextSuffix()
    {
        var (tenant, author, _, _) = await WorldAsync();
        var limits = new AgentCatalogLimits();
        var actor = ActAs(tenant, author, AuthorCodes, limits, recorder: _recorder, scope: _scope);
        var templates = new AgentTemplateService(
            GuardFor(tenant, author, AuthorCodes), new SqlRegisteredEngineSource(ConnectionString), actor.Agents, new RacingToolWriter(actor.Tools), actor.ToolReader,
            SettingsService(limits), new CatalogValidation(limits), limits,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentTemplateService>.Instance,
            ConnectionToolsFor(tenant, author, AuthorCodes, limits, actor));
        var result = await templates.UseAsync("document-extractor", Defaults, default);
        var tool = Assert.Single(result.Tools);
        Assert.Equal(("read_document_2", "Created"), (tool.ToolName, tool.Outcome));
        Assert.Equal(2, await ToolCountAsync(tenant));
    }

    /// <summary>Phase 2 rev 2: Use records the intended tool (pinned or not); publishing is refused with TOOLS_NOT_PUBLISHED while it is Draft, TOOLS_NOT_IN_DRAFT once published but unpinned, and succeeds with the tool once added.</summary>
    [Fact]
    public async Task Publish_AgentFromTemplate_IsRefusedUntilItsIntendedToolIsPublishedAndPinned()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var result = await templates.UseAsync("document-extractor", Defaults, default);
        var toolId = result.Tools[0].ToolId!.Value;
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentTemplateTools WHERE AgentId = @A AND ToolId = @T;", ("@A", result.AgentId), ("@T", toolId)));
        var detail = (await actor.AgentReader.GetAgentAsync(tenant, result.AgentId, default))!;
        var intended = Assert.Single(detail.IntendedTools);
        Assert.Equal((toolId, _scope.Prefix + "read_document", "Draft", (Guid?)null), (intended.ToolId, intended.Name, intended.LatestStatus, intended.LatestPublishedVersionId));

        var approver = ActAs(tenant, UserFor(tenant, 6), ApproverCodes);
        var draftRefusal = await Assert.ThrowsAsync<AgentCatalogToolsNotReadyException>(() => PublishAgentAsync(approver, result.DraftVersionId));
        Assert.Equal("TOOLS_NOT_PUBLISHED", draftRefusal.Code);
        Assert.Equal("1 tool is still Draft and would not be included: publish it first (Agent Hub › Tools), then publish the agent.", draftRefusal.Message);
        Assert.Equal(new[] { new NotReadyTool(toolId, _scope.Prefix + "read_document") }, draftRefusal.Tools);

        await PublishToolAsync(approver, result.Tools[0].ToolVersionId!.Value);
        var notInDraft = await Assert.ThrowsAsync<AgentCatalogToolsNotReadyException>(() => PublishAgentAsync(approver, result.DraftVersionId));
        Assert.Equal("TOOLS_NOT_IN_DRAFT", notInDraft.Code);
        Assert.Equal("1 published tool from the template is not in this draft: add it to the agent, then publish.", notInDraft.Message);
        var after = (await actor.AgentReader.GetAgentAsync(tenant, result.AgentId, default))!;
        var published = Assert.Single(after.IntendedTools);
        Assert.Equal(("Published", result.Tools[0].ToolVersionId), (published.LatestStatus, published.LatestPublishedVersionId));

        var v = (await actor.AgentReader.GetVersionAsync(tenant, result.DraftVersionId, default))!;
        await actor.Agents.SaveDraftVersionAsync(
            result.AgentId,
            new AgentDraft(v.SystemInstructions, v.ModelAlias, v.MaxIterations, v.MaxContextTokens, new[] { result.Tools[0].ToolVersionId!.Value },
                v.MaxToolCallsPerResponse, v.MaxToolCallsPerNode, v.InputSchemaJson, v.OutputSchemaJson),
            default);
        await PublishAgentAsync(approver, result.DraftVersionId);
        var final = (await actor.AgentReader.GetVersionAsync(tenant, result.DraftVersionId, default))!;
        Assert.Equal(DefinitionStatus.Published, final.Status);
        Assert.Equal(new[] { result.Tools[0].ToolVersionId!.Value }, final.ToolVersionIds);
    }

    /// <summary>Phase 2 rev 2: an agent that was not made from a template has no intended tools and publishes as before, with no tools.</summary>
    [Fact]
    public async Task Publish_AgentNotFromATemplate_IsNotAffected()
    {
        var (tenant, _, actor, _) = await WorldAsync();
        var agentId = await actor.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("plain-agent"), null), default);
        var draftId = await actor.Agents.SaveDraftVersionAsync(
            agentId, new AgentDraft("Do the task.", "standard", 5, 8000, Array.Empty<Guid>(), null, null, null, null), default);
        Assert.Empty((await actor.AgentReader.GetAgentAsync(tenant, agentId, default))!.IntendedTools);
        await PublishAgentAsync(ActAs(tenant, UserFor(tenant, 6), ApproverCodes), draftId);
        Assert.Equal(DefinitionStatus.Published, (await actor.AgentReader.GetVersionAsync(tenant, draftId, default))!.Status);
    }

    /// <summary>Phase 2: with every engine registered the two connection templates are Available (they are no longer shells), and a use with no connection is refused with a code before anything is created.</summary>
    [Theory]
    [InlineData("data-fetcher")]
    [InlineData("web-navigator")]
    public async Task ConnectionTemplate_IsAvailableWithItsEngine_AndNeedsAConnection(string id)
    {
        var tenant = await MainTenantAsync();
        var user = FixedUser(6);
        var templates = TemplatesFor(tenant, user, AuthorCodes, new AllEngines(), recorder: _recorder, scope: _scope);
        var summary = (await templates.ListAsync(default)).Single(t => t.TemplateId == id);
        Assert.Equal(AgentTemplateStatus.Available, summary.Status);
        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync(id, Defaults, default));
        Assert.Equal("CONNECTIONS_REQUIRED", ex.Code);
        Assert.Equal(0, await AgentCountAsync(tenant));
        Assert.Equal(0, await ToolCountAsync(tenant));
    }

    /// <summary>JSON helper for schema comparisons that ignore whitespace and key order.</summary>
    private static class Json
    {
        /// <summary>True when two JSON texts are structurally equal.</summary>
        /// <param name="a">First JSON text.</param>
        /// <param name="b">Second JSON text.</param>
        public static bool Same(string a, string b) =>
            System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(a), System.Text.Json.Nodes.JsonNode.Parse(b));
    }
}
