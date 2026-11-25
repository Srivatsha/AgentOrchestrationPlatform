// File: EndToEndPathTests.cs
// build-browser-engine part 2, the usable path END TO END against the real database and a real Chromium (no public internet):
//   1. a Browser definition is created and published through the real connector services (maker-checker), and a Browser connection with a start URL, outbound hosts, a Browser credential
//      scope and evidence settings is created and activated by a second person;
//   2. browser tools are saved, published and pinned to it through the real catalog writer (open_browser, a secure type_into with a shared Credential ASSET fixed by the author,
//      checked by the store against assets.Assets; get_text, get_page_url);
//   3. the published tool versions are read back from the catalog and run through the REAL BrowserToolRuntime, which loads the tool version, the connection and its active revision from
//      the same database, against the local test site: the session opens, the Credential asset is resolved from assets.Assets by the Runner's real
//      SQL resolver, the secure value is leased from the Broker double naming the browser connection, typed on the start-URL origin, and a read-back is refused.
// This test starts at the runtime (it needs no Runner composition). The Runner tool binding layer above the runtime (PinnedToolBinding to DefinitionToolRuntime.RunBrowserAsync) is covered
// by AgentRunner.Tests BrowserDispatchTests (the outcome mapping, the Retryable flag and the ids, over a fake IBrowserToolRuntime) and by MarkerSweepTests here (PinnedToolBinding over the
// REAL runtime and Chromium). Everything the run reads comes from rows the services wrote a moment earlier.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using AgentPlatform.BrowserEngine.Infrastructure.Runtime;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Connection, tool and run through the real catalog and a real browser.</summary>
[Collection("browser-live")]
public sealed class EndToEndPathTests
{
    private const string Scope = "portal-login";
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public EndToEndPathTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Runs one SQL statement against the test database.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private sealed class Caller : ICallerContextAccessor
    {
        /// <summary>Creates the caller context for one user.</summary>
        public Caller(Guid user) => CurrentUserId = user;

        public Guid CurrentUserId { get; }
    }

    private sealed class Tenant : ITenantContextAccessor
    {
        /// <summary>Creates the tenant context for one tenant.</summary>
        public Tenant(Guid tenant) => Current = new TenantId(tenant);

        public TenantId Current { get; }
    }

    private sealed class Permissions : IPermissionChecker
    {
        private readonly HashSet<string> _codes;

        /// <summary>Creates the checker over the permission codes the user holds.</summary>
        public Permissions(IEnumerable<string> codes) => _codes = new HashSet<string>(codes);

        /// <summary>Answers true only for a code in the held set.</summary>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(_codes.Contains(permissionCode));
    }

    private sealed class Projects : IProjectValidator
    {
        /// <summary>Accepts every project (the end-to-end tools are tenant level).</summary>
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(true);
    }

    /// <summary>Builds the real caller guard for a user holding the given permission codes.</summary>
    private static CatalogCallerGuard Guard(Guid tenant, Guid user, params string[] codes) =>
        new(new Tenant(tenant), new Caller(user), new Permissions(codes), NullLogger<CatalogCallerGuard>.Instance);

    /// <summary>Inserts a throwaway user and returns its id.</summary>
    private static async Task<Guid> UserAsync()
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, 'BrowserE2E');", ("@U", id), ("@E", id.ToString("N") + "@browser.tests.local"), ("@S", "browser-e2e-" + id.ToString("N")));
        return id;
    }

    /// <summary>Creates a Browser connection and tools through the real services, then runs them through the real runtime against the test site.</summary>
    [LiveFact]
    public async Task CreateConnectionActivateSaveAndRunATool()
    {
        var connectionString = TestDatabase.ConnectionString();
        await ConnectorCatalogTestSeed.EnsureBrowserOperationsAvailableAsync(connectionString);
        var tenant = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US');", ("@T", tenant), ("@N", "BrowserE2E " + tenant.ToString("N")));
        var (maker, checker, author, approver) = (await UserAsync(), await UserAsync(), await UserAsync(), await UserAsync());

        var limits = new AgentCatalogLimits();
        var policy = new BaseUrlPolicy(true, true, AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty);
        IConnectorDefinitionService Definitions(Guid user, params string[] codes) =>
            new ConnectorDefinitionService(new SqlConnectorDefinitionStore(connectionString), new SqlRegisteredEngineSource(connectionString), new ConnectorManifestValidator(), new ConnectorImporter(), Guard(tenant, user, codes), NullLogger<ConnectorDefinitionService>.Instance);
        IConnectionService Connections(Guid user, params string[] codes) =>
            new ConnectionService(new SqlConnectionStore(connectionString), policy, Guard(tenant, user, codes), NullLogger<ConnectionService>.Instance);
        IToolCatalogWriter Tools(Guid user, params string[] codes) =>
            new ToolCatalogWriter(new SqlToolCatalogStore(connectionString), new Projects(), Guard(tenant, user, codes), new CatalogValidation(limits), NullLogger<ToolCatalogWriter>.Instance);
        var toolReader = new ToolCatalogReader(new SqlToolCatalogStore(connectionString));

        // 1. definition and connection (maker-checker)
        var makerCodes = new[] { "agents.view", "connectors.manage" };
        var checkerCodes = new[] { "agents.view", "connectors.manage", "connectors.publish" };
        var created = await Definitions(maker, makerCodes).CreateAsync(new NewDefinition("b" + Guid.NewGuid().ToString("N")[..14], BrowserDefinitionRules.EngineType, BrowserDefinitionRules.Provider, "Portal browser", "E2E", "generic"), BrowserDefinitionRules.Manifest("Portal browser"), default);
        var checkerDefinitions = Definitions(checker, checkerCodes);
        await checkerDefinitions.PublishAsync(created.DefinitionVersionId, (await checkerDefinitions.GetVersionAsync(created.DefinitionVersionId, default)).RowVersion, default);
        var content = new ConnectionRevisionContent("http://allowed.test:7801/login", "{\"outboundHosts\":[\"other.test\"],\"screenshotOnFailure\":true}", "Browser", Scope, null);
        var connection = await Connections(maker, makerCodes).CreateAsync(created.DefinitionId, "portal-" + Guid.NewGuid().ToString("N")[..8], "E2E connection", content, default);
        var checkerConnections = Connections(checker, checkerCodes);
        await checkerConnections.ActivateRevisionAsync(connection.RevisionId, (await checkerConnections.GetRevisionAsync(connection.RevisionId, default)).RowVersion, default);

        // 2. tools: open, secure type (a shared Credential asset pointing at the connection's scope), read, url
        await ExecAsync("INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@T, NULL, N'Portal login', 5, N'Browser', @S);", ("@T", tenant), ("@S", Scope));
        var authorWriter = Tools(author, "agents.view", "tools.manage");
        var approverWriter = Tools(approver, "agents.view", "tools.publish");
        async Task<ToolVersionDefinition> PublishedAsync(string key, string? fixedJson)
        {
            var toolId = await authorWriter.CreateToolAsync(new CreateToolRequest(null, "e2e_" + key + "_" + Guid.NewGuid().ToString("N")[..6], "End to end " + key), default);
            var versionId = await authorWriter.SaveDraftVersionAsync(toolId, new ToolDraft("BrowserAutomation", "{}", "{}", ToolSideEffect.Write, null, null, key, new DefinitionPin(created.DefinitionVersionId, connection.ConnectionId, key, null, fixedJson)), default);
            var draft = (await toolReader.GetVersionsAsync(tenant, new[] { versionId }, default)).Single();
            await approverWriter.PublishVersionAsync(versionId, draft.RowVersion, default);
            var published = (await toolReader.GetVersionsAsync(tenant, new[] { versionId }, default)).Single();
            Assert.Equal(DefinitionStatus.Published, published.Status);
            Assert.Equal(("BrowserAutomation", "Browser", Scope), (published.ConnectorType, published.CredentialTargetType, published.CredentialScopeName));
            return published;
        }

        var open = await PublishedAsync("open_browser", "{\"url\":\"http://allowed.test:7801/login\"}");
        var secure = await PublishedAsync("type_into", "{\"target\":{\"strictSelector\":\"#pw\"},\"secureTextRef\":{\"credentialAsset\":\"Portal login\",\"field\":\"password\"}}");
        var read = await PublishedAsync("get_text", null);
        var currentUrl = await PublishedAsync("get_page_url", null);
        Assert.DoesNotContain("secureTextRef", secure.InputSchemaJson, StringComparison.Ordinal);

        // 3. run through the real runtime over the same database
        await using var harness = _fixture.NewHarness();
        var leaser = new FakeLeaser();
        var deliveries = new RecordingDeliveryAudit();
        var evidence = new RecordingEvidenceStore();
        var sink = new RecordingArtifactSink();
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(harness.Logs));
        var registration = new BrowserEngineRegistration(_fixture.Engine!, harness.Options, _ => null, factory.CreateLogger<BrowserEngineRegistration>());
        var runtime = new BrowserToolRuntime(
            new SqlConnectorDefinitionStore(connectionString), new SqlConnectionStore(connectionString), new FakeAttribution(), harness.Service, registration, evidence, sink, harness.Options, new BrowserEnvironment("Test"),
            AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty, harness.Audit, factory.CreateLogger<BrowserToolRuntime>(), leaser, deliveries,
            assets: new AgentPlatform.AgentRunner.Infrastructure.ExternalServices.SqlCredentialAssetResolver(connectionString));
        var run = Guid.NewGuid();
        BrowserToolCall Call(ToolVersionDefinition v, string arguments) =>
            new(tenant, run, "node-1", v.ToolVersionId, v.EffectiveOperationKey!, v.ConnectorDefinitionVersionId, v.ConnectionId, v.CredentialTargetType, v.CredentialScopeName, v.FixedParametersJson, arguments, v.MaxRecordsPerCall);

        Assert.True(registration.IsRegistered);
        var opened = await runtime.RunAsync(Call(open, "{}"), default);
        Assert.True(opened.IsOk, opened.ErrorCode + opened.ErrorMessage);
        var handle = JsonNode.Parse(opened.ResultJson!)!["sessionId"]!.GetValue<string>();

        var typed = await runtime.RunAsync(Call(secure, "{\"sessionId\":\"" + handle + "\"}"), default);
        Assert.True(typed.IsOk, typed.ErrorCode + typed.ErrorMessage);
        Assert.Equal(1, leaser.Revoked);
        Assert.Equal(connection.ConnectionId, leaser.Connections.Single()); // the lease names the browser connection (the Broker binds it to its Active revision)
        Assert.Equal(new[] { "secure_text.asset_resolved", "secure_text.lease_granted", "secure_text.used" }, harness.Audit.Names.Where(n => n.StartsWith("secure_text.", StringComparison.Ordinal)).ToArray());
        Assert.Contains(harness.Audit.Events, e => e.Event == "secure_text.used");
        Assert.True(deliveries.Records.Single(r => r.Delivery.Delivered).Required);
        var before = harness.Site.Hits("input-allowed.test");
        Assert.True(before >= 1 || await WaitAsync(() => harness.Site.Hits("input-allowed.test") >= 1));

        var refused = await runtime.RunAsync(Call(read, "{\"target\":{\"strictSelector\":\"#pw\"}}"), default);
        Assert.Equal(BrowserErrorCodes.ReadBackRefused, refused.ErrorCode);
        var url = await runtime.RunAsync(Call(currentUrl, "{}"), default);
        Assert.True(url.IsOk, url.ErrorCode);
        Assert.StartsWith("http://allowed.test:7801/login", JsonNode.Parse(url.ResultJson!)!["url"]!.GetValue<string>(), StringComparison.Ordinal);

        foreach (var sinkText in new[] { opened.ResultJson!, typed.ResultJson!, harness.Audit.Text, harness.Logs.Text })
        {
            Assert.DoesNotContain(leaser.Marker, sinkText, StringComparison.Ordinal);
        }

        // another tenant's id for the same tool is the same refusal as a missing connection (BE-C01)
        var foreign = Call(open, "{}") with { TenantId = Guid.NewGuid() };
        Assert.Equal(BrowserErrorCodes.ConnectionNotFound, (await runtime.RunAsync(foreign, default)).ErrorCode);
    }

    /// <summary>Polls a condition for up to three seconds.</summary>
    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 30 && !condition(); i++)
        {
            await Task.Delay(100);
        }

        return condition();
    }
}
