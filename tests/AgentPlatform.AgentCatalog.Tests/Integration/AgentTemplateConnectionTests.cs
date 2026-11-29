// File: AgentTemplateConnectionTests.cs
// Real-database tests of the connection half of "Use template" (build-starter-agents phase 2: Data Fetcher over Relational connections, Web Navigator over one Browser connection).
// The real stores, writers and the real approval path build approved connections; only the registered-engine source is a fixed stand-in so a Runner registering engines in the shared
// database cannot change an outcome. Proves:
//   * Data Fetcher attaches exactly the read operations of each chosen connection and nothing else; a second use REUSES the same tools (no duplicates) and pins the published ones;
//   * Web Navigator attaches the eight browser tools, plus the two secure type_into tools (username, password) when a Credential asset is given; a different asset gets its own
//     secure tools while the plain eight are reused; an unknown, wrongly pointed, other-project or non-Credential asset is refused with NOTHING created;
//   * every refusal (wrong engine, unapproved, too many or too few connections, duplicate, a connection of another tenant, an operation the connection does not offer or that has no
//     runtime, an asset where none is taken) creates no agent and no tool;
//   * project isolation: a tool of another project is never reused or named, one of the agent's own project is reused;
//   * no secret or asset name is in the result.
// The class holds the fixed Test Settings tenant (and Test Isolation as the other tenant) under their locks for each test (SettingsTenantTests): building approved connections asks for relational
// discover jobs, which are rate limited per tenant and per user. Each test also works through its own view of the tool catalog (ScopedToolCatalog: its tools are stored under a unique "tst-"
// prefix and only they are visible), and counts its own world's agents (by the ids the recorder saw) and tools (by the prefix).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Connection templates over the real catalog; see the file header.</summary>
public sealed class AgentTemplateConnectionTests : SettingsTenantTests
{
    private readonly ToolScope _scope = new();

    private readonly CatalogRecorder _recorder = CatalogRecorder.ForWorld();

    /// <summary>Holds Test Isolation too: the refusal test needs another tenant with an approved connection of its own.</summary>
    protected override bool WithOther => true;

    private const string Scope = "portal-login";

    /// <summary>Registers the engines the two templates need (and the HttpApi one the tool store needs), so availability and pin validation never depend on the shared database.</summary>
    private sealed class StarterEngines : IRegisteredEngineSource
    {
        /// <summary>Returns HttpApi, Relational (SqlServer), Browser (playwright) and Documents.</summary>
        /// <param name="cancellationToken">Ignored.</param>
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>
            {
                ["HttpApi"] = new HashSet<string> { "generic" },
                ["Relational"] = new HashSet<string> { "SqlServer" },
                ["Browser"] = new HashSet<string> { "playwright" },
                ["Documents"] = new HashSet<string> { "generic" },
            }));
    }

    /// <summary>A definition store that serves a rewritten manifest for the published version (to arrange a connection that lacks an operation) and delegates everything else.</summary>
    private sealed class ManifestRewritingStore : IConnectorDefinitionStore
    {
        private readonly IConnectorDefinitionStore _inner;
        private readonly Func<string, string> _rewrite;

        /// <summary>Wraps the real store.</summary>
        /// <param name="inner">The real definition store.</param>
        /// <param name="rewrite">Maps the real manifest text to the one the service sees.</param>
        public ManifestRewritingStore(IConnectorDefinitionStore inner, Func<string, string> rewrite)
        {
            _inner = inner;
            _rewrite = rewrite;
        }

        /// <inheritdoc />
        public async Task<DefinitionVersionRecord?> FindVersionAsync(Guid tenantId, Guid definitionVersionId, CancellationToken cancellationToken)
        {
            var version = await _inner.FindVersionAsync(tenantId, definitionVersionId, cancellationToken);
            return version is null ? null : version with { ManifestJson = _rewrite(version.ManifestJson) };
        }

        /// <inheritdoc />
        public Task<DefinitionCreated> InsertAsync(Guid tenantId, Guid userId, NewDefinition definition, string manifestJson, CancellationToken cancellationToken) => _inner.InsertAsync(tenantId, userId, definition, manifestJson, cancellationToken);

        /// <inheritdoc />
        public Task<IReadOnlyList<DefinitionSummary>> ListAsync(Guid tenantId, bool includeArchived, CancellationToken cancellationToken) => _inner.ListAsync(tenantId, includeArchived, cancellationToken);

        /// <inheritdoc />
        public Task<DefinitionDetail?> FindAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken) => _inner.FindAsync(tenantId, definitionId, cancellationToken);

        /// <inheritdoc />
        public Task<Guid> SaveDraftAsync(Guid tenantId, Guid definitionId, Guid userId, string manifestJson, CancellationToken cancellationToken) => _inner.SaveDraftAsync(tenantId, definitionId, userId, manifestJson, cancellationToken);

        /// <inheritdoc />
        public Task PublishAsync(Guid tenantId, Guid definitionVersionId, Guid userId, byte[] expectedRowVersion, Action<DefinitionVersionRecord> validate, CancellationToken cancellationToken) => _inner.PublishAsync(tenantId, definitionVersionId, userId, expectedRowVersion, validate, cancellationToken);

        /// <inheritdoc />
        public Task DeprecateAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken) => _inner.DeprecateAsync(tenantId, definitionVersionId, userId, cancellationToken);

        /// <inheritdoc />
        public Task ArchiveDefinitionAsync(Guid tenantId, Guid definitionId, Guid userId, CancellationToken cancellationToken) => _inner.ArchiveDefinitionAsync(tenantId, definitionId, userId, cancellationToken);

        /// <inheritdoc />
        public Task ArchiveVersionAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken) => _inner.ArchiveVersionAsync(tenantId, definitionVersionId, userId, cancellationToken);
    }

    private static readonly string[] BrowserKeys = { "open_browser", "navigate_to_url", "click", "type_into", "get_text", "extract_table", "wait_for_element", "take_screenshot" };

    private static UseAgentTemplateRequest Use(Guid? project = null, string? asset = null, params Guid[] connections) =>
        new(null, project, "standard", ConnectionIds: connections, CredentialAsset: asset);

    /// <summary>How many tools of this world exist in the tenant (counted in the database by the world's unique name prefix).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count.</returns>
    private Task<long> ToolCountAsync(Guid tenant) =>
        ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T AND Name LIKE @P;", ("@T", tenant), ("@P", _scope.Prefix + "%"));

    /// <summary>How many agents of this world exist in the tenant (counted in the database by the ids the world's writer returned).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count (zero when the world created no agent).</returns>
    private async Task<long> AgentCountAsync(Guid tenant)
    {
        var ids = _recorder.AgentIds;
        return ids.Count == 0
            ? 0
            : await ScalarAsync($"SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T AND AgentId IN ({string.Join(",", ids.Select(i => $"'{i:D}'"))});", ("@T", tenant));
    }

    /// <summary>Asserts a refusal left no agent and no tool behind.</summary>
    /// <param name="tenant">The tenant.</param>
    private async Task NothingCreatedAsync(Guid tenant)
    {
        Assert.Equal(0, await AgentCountAsync(tenant));
        Assert.Equal(0, await ToolCountAsync(tenant));
    }

    /// <summary>Takes a held tenant, a fixed caller who can use templates and manage tools, and the template service over the stand-in engines, both over the world's recorder and tool scope.</summary>
    /// <param name="inTenant">The held tenant: null for Test Settings, or Test Isolation for "the other tenant".</param>
    private async Task<(Guid Tenant, Guid User, Actor Actor, AgentTemplateService Templates)> WorldAsync(Guid? inTenant = null)
    {
        var tenant = await TenantAsync(inTenant ?? HeldTenant);
        var user = UserFor(tenant, 0);
        return (tenant, user, ActAs(tenant, user, AuthorCodes, engines: new StarterEngines(), recorder: _recorder, scope: _scope), TemplatesFor(tenant, user, AuthorCodes, new StarterEngines(), _recorder, _scope));
    }

    /// <summary>Builds and approves a SQL Server connection with two read operations (read_orders, read_vendors) in an existing tenant, through the real wizard and approval path.</summary>
    private static async Task<Guid> ApprovedRelationalAsync(Guid tenant)
    {
        await ConnectorFrameworkSupport.EnsureDefinitionOperationAsync();
        var audit = new RecordingWizardAudit();
        var rel = new RecordingRelationalAudit();
        var maker = RelationalWizardSupport.Act(tenant, UserFor(tenant, 0), ConnectionWizardSupport.MakerCodes, audit, rel);
        var checker = RelationalWizardSupport.Act(tenant, UserFor(tenant, 1), ConnectionWizardSupport.CheckerCodes, audit, rel);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await maker.Relational.RequestJobAsync(saved.ConnectionId, "discover", default);
        await RelationalWizardSupport.CompleteIntrospectionAsync(job.JobId);
        await maker.Wizard.SaveDraftAsync(
            RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("tools"), selection: new RelationalDiscoverySelection(job.JobId, new[] { "read_orders", "read_vendors" })), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
        return saved.ConnectionId;
    }

    /// <summary>Builds a SQL Server connection that is saved but NOT approved.</summary>
    private static async Task<Guid> UnapprovedRelationalAsync(Guid tenant)
    {
        var maker = RelationalWizardSupport.Act(tenant, UserFor(tenant, 0), ConnectionWizardSupport.MakerCodes, new RecordingWizardAudit(), new RecordingRelationalAudit());
        return (await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default)).ConnectionId;
    }

    /// <summary>Builds an active Browser connection (a Browser definition published by a checker, a revision activated by a checker) in an existing tenant.</summary>
    private static async Task<Guid> ApprovedBrowserAsync(Guid tenant, string? scope = Scope)
    {
        await ConnectorCatalogTestSeed.EnsureBrowserOperationsAvailableAsync(ConnectionString);
        var maker = ConnectorServiceSupport.ActAsConnector(tenant, UserFor(tenant, 0), ConnectorServiceSupport.MakerCodes);
        var checker = ConnectorServiceSupport.ActAsConnector(tenant, UserFor(tenant, 1), ConnectorServiceSupport.ConnectorAdminCodes);
        var created = await maker.Definitions.CreateAsync(
            new NewDefinition(ConnectorServiceSupport.NewKey(), BrowserDefinitionRules.EngineType, BrowserDefinitionRules.Provider, "Portal browser", "Test", "generic"),
            BrowserDefinitionRules.Manifest("Portal browser"), default);
        await checker.Definitions.PublishAsync(created.DefinitionVersionId, await ConnectorServiceSupport.TokenAsync(checker, created.DefinitionVersionId), default);
        var content = new ConnectionRevisionContent(
            "https://" + ConnectorServiceSupport.AllowedHost + "/start",
            "{\"outboundHosts\":[\"cdn.example.test\"],\"sessionMode\":\"perRun\",\"acceptDownloads\":false,\"screenshotOnFailure\":true,\"trace\":false}",
            scope is null ? null : "Browser", scope, null);
        var connection = await maker.Connections.CreateAsync(created.DefinitionId, FixedTestData.UniqueName("browser"), "A browser connection", content, default);
        var revision = await checker.Connections.GetRevisionAsync(connection.RevisionId, default);
        await checker.Connections.ActivateRevisionAsync(connection.RevisionId, revision.RowVersion, default);
        return connection.ConnectionId;
    }

    /// <summary>Inserts a Credential asset row (a pointer to a vault scope, never a secret); a null project is a shared asset.</summary>
    private static Task CredentialAssetAsync(Guid tenant, Guid? project, string name, string scope = Scope) =>
        ExecAsync(
            "INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@T, @P, @N, 5, N'Browser', @S);",
            ("@T", tenant), ("@P", project), ("@N", name), ("@S", scope));

    /// <summary>Publishes every tool version of a result as an approver (the pin needs a published version), with the stand-in engines.</summary>
    private static async Task PublishAllAsync(Guid tenant, UseAgentTemplateResult result)
    {
        var approver = ActAs(tenant, UserFor(tenant, 3), ApproverCodes, engines: new StarterEngines());
        foreach (var tool in result.Tools)
        {
            await PublishToolAsync(approver, tool.ToolVersionId!.Value);
        }
    }

    // ---------------------------------------------------------------- Data Fetcher

    /// <summary>Data Fetcher over one approved Relational connection attaches exactly its read operations (drafts, nothing else), pinned to that connection, with the draft reported in the next steps.</summary>
    [Fact]
    public async Task DataFetcher_OneConnection_AttachesExactlyItsReadOperations()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var connection = await ApprovedRelationalAsync(tenant);

        var result = await templates.UseAsync("data-fetcher", Use(null, null, connection), default);

        Assert.Equal(2, result.TemplateVersion);
        Assert.Equal(new[] { "read_orders", "read_vendors" }, await OperationKeysAsync(actor, tenant, result));
        Assert.All(result.Tools, t => Assert.Equal(("Created", false, connection), (t.Outcome, t.Pinned, t.ConnectionId!.Value)));
        Assert.Equal(2, await ToolCountAsync(tenant));
        var version = (await actor.AgentReader.GetVersionAsync(tenant, result.DraftVersionId, default))!;
        Assert.Empty(version.ToolVersionIds); // drafts are not pinned
        Assert.Equal(DefinitionStatus.Draft, version.Status);
        Assert.StartsWith("Publish these tools first: ", result.NextSteps[0], StringComparison.Ordinal);
        Assert.All(result.Tools, t => Assert.Contains(t.ToolName, result.NextSteps[0], StringComparison.Ordinal));
        Assert.DoesNotContain("PO-", JsonSerializer.Serialize(result), StringComparison.Ordinal);

        // Rev 2: publishing the agent while both generated tools are Draft is refused, naming both (plural message).
        var approver = ActAs(tenant, UserFor(tenant, 6), ApproverCodes);
        var refusal = await Assert.ThrowsAsync<AgentCatalogToolsNotReadyException>(() => PublishAgentAsync(approver, result.DraftVersionId));
        Assert.Equal("TOOLS_NOT_PUBLISHED", refusal.Code);
        Assert.Equal("2 tools are still Draft and would not be included: publish them first (Agent Hub › Tools), then publish the agent.", refusal.Message);
        Assert.Equal(result.Tools.Select(t => t.ToolId!.Value).OrderBy(x => x), refusal.Tools.Select(t => t.ToolId).OrderBy(x => x));
    }

    /// <summary>A second use reuses the same tools (no duplicate rows); once the tools are published the agent pins exactly them.</summary>
    [Fact]
    public async Task DataFetcher_SecondUse_ReusesTheSameTools_AndPinsPublishedOnes()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var connection = await ApprovedRelationalAsync(tenant);
        var first = await templates.UseAsync("data-fetcher", Use(null, null, connection), default);

        var second = await templates.UseAsync("data-fetcher", Use(null, null, connection) with { Name = FixedTestData.UniqueName("second-fetcher") }, default);
        Assert.All(second.Tools, t => Assert.Equal(("Reused", false), (t.Outcome, t.Pinned)));
        Assert.Equal(first.Tools.Select(t => t.ToolId).OrderBy(x => x), second.Tools.Select(t => t.ToolId).OrderBy(x => x));
        Assert.Equal(2, await ToolCountAsync(tenant));

        await PublishAllAsync(tenant, first);
        var third = await templates.UseAsync("data-fetcher", Use(null, null, connection) with { Name = FixedTestData.UniqueName("third-fetcher") }, default);
        Assert.All(third.Tools, t => Assert.Equal(("Reused", true), (t.Outcome, t.Pinned)));
        Assert.Equal(2, await ToolCountAsync(tenant));
        var version = (await actor.AgentReader.GetVersionAsync(tenant, third.DraftVersionId, default))!;
        Assert.Equal(first.Tools.Select(t => t.ToolVersionId!.Value).OrderBy(x => x), version.ToolVersionIds.OrderBy(x => x));
        Assert.DoesNotContain(third.NextSteps, s => s.StartsWith("Publish these tools first", StringComparison.Ordinal));
    }

    /// <summary>Two connections give each its own read tools, and only those.</summary>
    [Fact]
    public async Task DataFetcher_TwoConnections_AttachesEachOnesOperations()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var a = await ApprovedRelationalAsync(tenant);
        var b = await ApprovedRelationalAsync(tenant);

        var result = await templates.UseAsync("data-fetcher", Use(null, null, a, b), default);

        Assert.Equal(4, result.Tools.Count);
        Assert.Equal(2, result.Tools.Count(t => t.ConnectionId == a));
        Assert.Equal(2, result.Tools.Count(t => t.ConnectionId == b));
        Assert.Equal(4, result.Tools.Select(t => t.ToolName).Distinct().Count());
        Assert.Equal(4, await ToolCountAsync(tenant));
        Assert.NotNull(actor);
    }

    // ---------------------------------------------------------------- Web Navigator

    /// <summary>Web Navigator with no asset attaches exactly the eight browser tools, pinned to the one connection.</summary>
    [Fact]
    public async Task WebNavigator_WithoutAsset_AttachesTheEightTools()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var connection = await ApprovedBrowserAsync(tenant);

        var result = await templates.UseAsync("web-navigator", Use(null, null, connection), default);

        Assert.Equal(BrowserKeys, await OperationKeysAsync(actor, tenant, result));
        Assert.Equal(8, await ToolCountAsync(tenant));
        var versions = await actor.ToolReader.GetVersionsAsync(tenant, result.Tools.Select(t => t.ToolVersionId!.Value).ToList(), default);
        Assert.All(versions, v => Assert.Equal(("BrowserAutomation", connection, true), (v.ConnectorType, v.ConnectionId!.Value, v.FixedParametersJson is null or "{}" or "")));
    }

    /// <summary>With a Credential asset Web Navigator attaches the eight tools plus two secure type_into tools whose fixed reference names the asset and the field (never a value).</summary>
    [Fact]
    public async Task WebNavigator_WithAsset_AttachesEightPlusTwoSecureTools()
    {
        var (tenant, _, actor, templates) = await WorldAsync();
        var connection = await ApprovedBrowserAsync(tenant);
        await CredentialAssetAsync(tenant, null, "Portal login");

        var result = await templates.UseAsync("web-navigator", Use(null, "Portal login", connection), default);

        Assert.Equal(10, result.Tools.Count);
        Assert.Equal(10, await ToolCountAsync(tenant));
        var versions = (await actor.ToolReader.GetVersionsAsync(tenant, result.Tools.Select(t => t.ToolVersionId!.Value).ToList(), default)).ToList();
        var secure = versions.Where(v => v.FixedParametersJson is { Length: > 2 }).ToList();
        Assert.Equal(2, secure.Count);
        Assert.All(secure, v => Assert.Equal("type_into", v.DefinitionOperationKey));
        Assert.Equal(new[] { "password", "username" }, secure.Select(v => JsonDocument.Parse(v.FixedParametersJson!).RootElement.GetProperty("secureTextRef").GetProperty("field").GetString()!).OrderBy(x => x).ToArray());
        Assert.All(secure, v => Assert.Equal("Portal login", JsonDocument.Parse(v.FixedParametersJson!).RootElement.GetProperty("secureTextRef").GetProperty("credentialAsset").GetString()));
        Assert.Equal(3, versions.Count(v => v.DefinitionOperationKey == "type_into")); // the plain one among the eight, plus the two secure ones
        Assert.DoesNotContain("Portal login", JsonSerializer.Serialize(result), StringComparison.Ordinal);

        // A second use reuses all ten, and nothing new is created.
        var again = await templates.UseAsync("web-navigator", Use(null, "Portal login", connection) with { Name = FixedTestData.UniqueName("again") }, default);
        Assert.All(again.Tools, t => Assert.Equal("Reused", t.Outcome));
        Assert.Equal(result.Tools.Select(t => t.ToolId).OrderBy(x => x), again.Tools.Select(t => t.ToolId).OrderBy(x => x));
        Assert.Equal(10, await ToolCountAsync(tenant));

        // Published tools are pinned by a later use: all ten.
        await PublishAllAsync(tenant, result);
        var pinned = await templates.UseAsync("web-navigator", Use(null, "Portal login", connection) with { Name = FixedTestData.UniqueName("pinned") }, default);
        Assert.All(pinned.Tools, t => Assert.True(t.Pinned));
        Assert.Equal(10, (await actor.AgentReader.GetVersionAsync(tenant, pinned.DraftVersionId, default))!.ToolVersionIds.Count);
    }

    /// <summary>
    /// build-browser-connection-wizard: a Web Navigator Use over a connection the BROWSER WIZARD made (owned definition, approved by a second person, no tools generated) and a Credential asset that
    /// points at the connection's own pair passes the real secure-text asset check (SqlSecureTextAssetCheck) and attaches the eight tools plus the two secure ones.
    /// </summary>
    [Fact]
    public async Task WebNavigator_OverAWizardMadeBrowserConnection_PassesTheSecureTextAssetCheck()
    {
        var (tenant, _, _, templates) = await WorldAsync();
        await ConnectorCatalogTestSeed.EnsureBrowserOperationsAvailableAsync(ConnectionString);
        var maker = BrowserWizardSupport.Act(tenant, UserFor(tenant, 6), ConnectionWizardSupport.MakerCodes);
        var checker = BrowserWizardSupport.Act(tenant, UserFor(tenant, 7), ConnectionWizardSupport.CheckerCodes);
        var saved = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
        await CredentialAssetAsync(tenant, null, "Wizard portal login", BrowserWizardSupport.Scope);

        var result = await templates.UseAsync("web-navigator", Use(null, "Wizard portal login", saved.ConnectionId), default);

        Assert.Equal(10, result.Tools.Count);
        Assert.Equal(10, await ToolCountAsync(tenant));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T AND Name LIKE N'%wizard%';", ("@T", tenant))); // the wizard itself generated no tool

        // An asset pointing at another scope than the connection's is refused by the same check.
        await CredentialAssetAsync(tenant, null, "Other scope login", "another-scope");
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync("web-navigator", Use(null, "Other scope login", saved.ConnectionId) with { Name = FixedTestData.UniqueName("other") }, default));
        Assert.NotNull(refused.Code);
    }

    /// <summary>A different asset gets its own two secure tools (the same-secure-reference rule); the plain eight are reused.</summary>
    [Fact]
    public async Task WebNavigator_DifferentAsset_ReusesPlainToolsButNotSecureOnes()
    {
        var (tenant, _, _, templates) = await WorldAsync();
        var connection = await ApprovedBrowserAsync(tenant);
        await CredentialAssetAsync(tenant, null, "Portal login");
        await CredentialAssetAsync(tenant, null, "Portal login B");
        await templates.UseAsync("web-navigator", Use(null, "Portal login", connection), default);

        var second = await templates.UseAsync("web-navigator", Use(null, "Portal login B", connection) with { Name = FixedTestData.UniqueName("b") }, default);

        Assert.Equal(8, second.Tools.Count(t => t.Outcome == "Reused"));
        Assert.Equal(2, second.Tools.Count(t => t.Outcome == "Created"));
        Assert.Equal(12, await ToolCountAsync(tenant));
    }

    /// <summary>An unknown asset, a non-Credential asset, another project's asset and an asset pointing at another scope are refused with the store's own codes, and nothing is created.</summary>
    [Fact]
    public async Task WebNavigator_UnusableAsset_IsRefusedBeforeAnythingIsCreated()
    {
        var (tenant, user, _, templates) = await WorldAsync();
        var connection = await ApprovedBrowserAsync(tenant);
        var otherProject = await CreateProjectAsync(tenant, user);
        await CredentialAssetAsync(tenant, null, "Other scope login", "another-scope");
        await CredentialAssetAsync(tenant, otherProject, "Project login");
        await ExecAsync("INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, TextValue) VALUES (@T, NULL, N'Plain text', 1, N'not a credential');", ("@T", tenant));

        foreach (var (asset, code) in new[]
        {
            ("Missing login", "SECURE_TEXT_ASSET_NOT_FOUND"), ("Plain text", "SECURE_TEXT_ASSET_NOT_FOUND"), ("Project login", "SECURE_TEXT_ASSET_NOT_FOUND"),
            ("Other scope login", "SECURE_TEXT_SCOPE_MISMATCH"),
        })
        {
            var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync("web-navigator", Use(null, asset, connection), default));
            Assert.Equal(code, ex.Code);
            Assert.DoesNotContain(asset, ex.Message, StringComparison.Ordinal);
            await NothingCreatedAsync(tenant);
        }

        // The project's own asset is reachable from an agent in that project.
        var ok = await templates.UseAsync("web-navigator", Use(otherProject, "Project login", connection), default);
        Assert.Equal(10, ok.Tools.Count);
    }

    /// <summary>A connection without a credential cannot back the secure tools: SECURE_TEXT_SCOPE_MISMATCH, nothing created.</summary>
    [Fact]
    public async Task WebNavigator_ConnectionWithoutCredential_RefusesTheAsset()
    {
        var (tenant, _, _, templates) = await WorldAsync();
        var connection = await ApprovedBrowserAsync(tenant, scope: null);
        await CredentialAssetAsync(tenant, null, "Portal login");

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => templates.UseAsync("web-navigator", Use(null, "Portal login", connection), default));

        Assert.Equal("SECURE_TEXT_SCOPE_MISMATCH", ex.Code);
        await NothingCreatedAsync(tenant);
    }

    // ---------------------------------------------------------------- refusals

    /// <summary>Every refusal that can be reached through the real stores creates no agent and no tool.</summary>
    [Fact]
    public async Task Refusals_CreateNothing()
    {
        var (tenant, _, _, templates) = await WorldAsync();
        var relational = await ApprovedRelationalAsync(tenant);
        var browser = await ApprovedBrowserAsync(tenant);
        var unapproved = await UnapprovedRelationalAsync(tenant);
        var (otherTenant, _, _, _) = await WorldAsync(HeldOtherTenant);
        var foreign = await ApprovedRelationalAsync(otherTenant);

        async Task<T> Refused<T>(string template, UseAgentTemplateRequest request) where T : Exception
        {
            var ex = await Assert.ThrowsAsync<T>(() => templates.UseAsync(template, request, default));
            await NothingCreatedAsync(tenant);
            return ex;
        }

        Assert.Equal("CONNECTIONS_REQUIRED", (await Refused<AgentCatalogValidationException>("data-fetcher", Use())).Code);
        Assert.Equal("CONNECTIONS_REQUIRED", (await Refused<AgentCatalogValidationException>("web-navigator", Use())).Code);
        Assert.Equal("TOO_MANY_CONNECTIONS", (await Refused<AgentCatalogValidationException>("data-fetcher", Use(null, null, Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray()))).Code);
        Assert.Equal("TOO_MANY_CONNECTIONS", (await Refused<AgentCatalogValidationException>("web-navigator", Use(null, null, browser, Guid.NewGuid()))).Code);
        Assert.Equal("DUPLICATE_CONNECTION", (await Refused<AgentCatalogValidationException>("data-fetcher", Use(null, null, relational, relational))).Code);
        Assert.Equal("CONNECTION_ENGINE_MISMATCH", (await Refused<AgentCatalogValidationException>("data-fetcher", Use(null, null, browser))).Code);
        Assert.Equal("CONNECTION_ENGINE_MISMATCH", (await Refused<AgentCatalogValidationException>("web-navigator", Use(null, null, relational))).Code);
        Assert.Equal("CONNECTION_NOT_APPROVED", (await Refused<AgentCatalogConflictException>("data-fetcher", Use(null, null, unapproved))).Code);
        Assert.Equal("CONNECTION_NOT_APPROVED", (await Refused<AgentCatalogConflictException>("data-fetcher", Use(null, null, relational, unapproved))).Code);
        await Refused<AgentCatalogNotFoundException>("data-fetcher", Use(null, null, Guid.NewGuid()));
        await Refused<AgentCatalogNotFoundException>("data-fetcher", Use(null, null, foreign)); // another tenant's connection: the same answer as a missing one
        Assert.Equal("CREDENTIAL_ASSET_NOT_SUPPORTED", (await Refused<AgentCatalogValidationException>("data-fetcher", Use(null, "Portal login", relational))).Code);
        Assert.Equal("CONNECTIONS_NOT_ACCEPTED", (await Refused<AgentCatalogValidationException>("validator", Use(null, null, relational))).Code);
        Assert.Equal("CONNECTIONS_NOT_ACCEPTED", (await Refused<AgentCatalogValidationException>("validator", Use(null, "Portal login"))).Code);
        Assert.Equal("CREDENTIAL_ASSET_INVALID", (await Refused<AgentCatalogValidationException>("web-navigator", Use(null, new string('x', 201), browser))).Code);
    }

    /// <summary>A connection that does not offer a needed operation (no read operation; an operation with no runtime) is refused with OPERATION_NOT_AVAILABLE before anything is written.</summary>
    [Fact]
    public async Task MissingOrPlannedOperation_IsRefused_BeforeAnythingIsCreated()
    {
        var (tenant, _, actor, _) = await WorldAsync();
        var relational = await ApprovedRelationalAsync(tenant);
        var browser = await ApprovedBrowserAsync(tenant);
        var connections = new SqlConnectionStore(ConnectionString);
        var emptyManifest = new ManifestRewritingStore(new SqlConnectorDefinitionStore(ConnectionString), _ => "{\"manifestVersion\":1,\"engine\":\"Relational\",\"provider\":\"SqlServer\",\"operations\":[]}");
        var service = new TemplateConnectionToolService(
            connections, emptyManifest, new ConnectionDraftToolService(connections, emptyManifest, actor.Tools, GuardFor(tenant, actor.UserId, AuthorCodes), NullLogger<ConnectionDraftToolService>.Instance),
            actor.Tools, actor.ToolReader, new SqlSecureTextAssetCheck(ConnectionString), new AgentCatalogLimits(), NullLogger<TemplateConnectionToolService>.Instance);

        var noReads = await Assert.ThrowsAsync<AgentCatalogConflictException>(
            () => service.PlanAsync(tenant, AgentTemplateLoader.Find("data-fetcher")!, Use(null, null, relational), default));
        Assert.Equal("OPERATION_NOT_AVAILABLE", noReads.Code);

        // A template that asks the Browser connection for an operation that has no runtime.
        var needs = AgentTemplateLoader.Find("web-navigator")!.ConnectionTools! with { Operations = new[] { "open_browser", "teleport" } };
        var custom = AgentTemplateLoader.Find("web-navigator")! with { ConnectionTools = needs };
        var planned = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => service.PlanAsync(tenant, custom, Use(null, null, browser), default));
        Assert.Equal("OPERATION_NOT_AVAILABLE", planned.Code);
        Assert.Contains("teleport", planned.Message, StringComparison.Ordinal);
        await NothingCreatedAsync(tenant);
    }

    /// <summary>A plan that would attach more tools than an agent may pin is refused with TEMPLATE_TOOL_LIMIT and creates nothing.</summary>
    [Fact]
    public async Task TooManyTools_IsRefused()
    {
        var (tenant, _, actor, _) = await WorldAsync();
        var relational = await ApprovedRelationalAsync(tenant);
        var limits = new AgentCatalogLimits { MaxToolsPerAgent = 1 };
        var service = ConnectionToolsFor(tenant, actor.UserId, AuthorCodes, limits, actor);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(
            () => service.PlanAsync(tenant, AgentTemplateLoader.Find("data-fetcher")!, Use(null, null, relational), default));

        Assert.Equal("TEMPLATE_TOOL_LIMIT", ex.Code);
        await NothingCreatedAsync(tenant);
    }

    /// <summary>A caller who may manage agents but not tools still gets the agent draft, with each tool reported NotCreated and a next step.</summary>
    [Fact]
    public async Task CallerWithoutToolsManage_GetsNotCreatedTools()
    {
        var (tenant, _, _, _) = await WorldAsync();
        var connection = await ApprovedRelationalAsync(tenant);
        var templates = TemplatesFor(tenant, UserFor(tenant, 6), new[] { "agents.view", "agents.manage" }, new StarterEngines(), _recorder, _scope);

        var result = await templates.UseAsync("data-fetcher", Use(null, null, connection), default);

        Assert.Equal(2, result.Tools.Count);
        Assert.All(result.Tools, t => Assert.Equal(("NotCreated", false), (t.Outcome, t.Pinned)));
        Assert.Equal(0, await ToolCountAsync(tenant));
        Assert.Equal(1, await AgentCountAsync(tenant));
        Assert.Contains(result.NextSteps, s => s.Contains("manage tools", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- isolation

    /// <summary>A tool of another project that already runs the operation is never reused or named by a tenant-wide use; a use inside that project reuses it.</summary>
    [Fact]
    public async Task ProjectIsolation_ToolOfAnotherProjectIsNeverReusedOrNamed()
    {
        var (tenant, user, actor, templates) = await WorldAsync();
        var connection = await ApprovedRelationalAsync(tenant);
        var project = await CreateProjectAsync(tenant, user);
        var inProject = await templates.UseAsync("data-fetcher", Use(project, null, connection) with { Name = FixedTestData.UniqueName("in-project") }, default);
        await PublishAllAsync(tenant, inProject);
        var projectToolIds = inProject.Tools.Select(t => t.ToolId!.Value).ToHashSet();
        var projectToolNames = inProject.Tools.Select(t => t.ToolName).ToHashSet();
        Assert.All(inProject.Tools, t => Assert.Equal("Created", t.Outcome));

        var wide = await templates.UseAsync("data-fetcher", Use(null, null, connection) with { Name = FixedTestData.UniqueName("tenant-wide") }, default);

        Assert.All(wide.Tools, t => Assert.Equal("Created", t.Outcome));
        Assert.DoesNotContain(wide.Tools, t => projectToolIds.Contains(t.ToolId!.Value));
        Assert.DoesNotContain(wide.Tools, t => projectToolNames.Contains(t.ToolName));
        Assert.DoesNotContain(wide.NextSteps, s => projectToolNames.Any(n => s.Contains("'" + n + "'", StringComparison.Ordinal)));
        Assert.Equal(4, await ToolCountAsync(tenant));

        var again = await templates.UseAsync("data-fetcher", Use(project, null, connection) with { Name = FixedTestData.UniqueName("in-project-again") }, default);
        Assert.All(again.Tools, t => Assert.Equal(("Reused", true), (t.Outcome, t.Pinned)));
        Assert.Equal(projectToolIds.OrderBy(x => x), again.Tools.Select(t => t.ToolId!.Value).OrderBy(x => x));
        Assert.NotNull(actor);
    }

    /// <summary>Lists the operation keys of the tools in a result, in result order, from the stored pins.</summary>
    /// <param name="actor">The reader.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="result">The use result.</param>
    /// <returns>The operation keys, ordered like the result (Relational results are ordered by key for a stable comparison).</returns>
    private static async Task<string[]> OperationKeysAsync(Actor actor, Guid tenant, UseAgentTemplateResult result)
    {
        var versions = await actor.ToolReader.GetVersionsAsync(tenant, result.Tools.Select(t => t.ToolVersionId!.Value).ToList(), default);
        var byId = versions.ToDictionary(v => v.ToolVersionId, v => v.DefinitionOperationKey!);
        var keys = result.Tools.Select(t => byId[t.ToolVersionId!.Value]).ToArray();
        return keys.Contains("open_browser") ? keys : keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }
}
