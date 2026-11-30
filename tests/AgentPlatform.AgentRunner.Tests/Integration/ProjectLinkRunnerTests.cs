// File: ProjectLinkRunnerTests.cs
// build-project-connections A5 on the Runner, with the REAL gate reader (SqlProjectConnectionLinkGate) over the real link tables on the test database named by AGENTPLATFORM_TEST_DATABASE (migrations
// 0069 and 0070 applied), the real DefinitionToolRuntime and the real SQL stores of DefinitionRig:
//   * a project with an approved link runs; a project with none is refused PROJECT_NOT_LINKED with the plain message naming the connection, and NOTHING is sent: no session, no lease, no socket;
//   * a run outside a project is served only by the NULL-project link (never "any link"), and a project run never by the NULL-project link;
//   * a link that grants only picked operations refuses an unlisted operation (OPERATION_NOT_ALLOWED, the message names the operation) and runs a listed one;
//   * a removed link refuses the next call; a Pending first request is not a link; a Pending change leaves the approved login in force;
//   * SE-P07: a link whose login is a pair the connection replaced is refused LINK_LOGIN_INVALID with the plain message;
//   * the gate runs FIRST: before the Relational and Browser dispatch (the engine runtimes are never reached) and with the pinned operation key;
//   * the refusal flows as the brief says: the agent step FAILS (Validation, not retried, the model is called once and never told), a tool.run step fails Validation with the same plain message;
//   * the whole path against a REAL Credential Broker process: the lease is issued for the PROJECT LINK's login (a pair the connection never used), the upstream sees that login's value, the lease
//     record and the delivery audit hold the issued pair and the link, and an unlinked project requests no lease at all.
// Needs the SQL Server test database and, for the Broker test, a built Credential Broker (the test builds it).
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Net;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Execution;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>The Runner's project link gate and its failure semantics.</summary>
public sealed class ProjectLinkRunnerTests
{
    private static Task Json(HttpListenerContext c, string body) => LoopbackServer.WriteAsync(c, 200, "application/json", body);

    private static Task<DefinitionRig> RigAsync(bool link = true, Action<IServiceCollection>? replace = null) => CreateAsync((c, _) => Json(c, Items(2)), link: link, replace: replace);

    private static Task<DefinitionToolOutcome> CallRunAsync(DefinitionRig rig, Guid runId) =>
        rig.Runtime.RunAsync(new DefinitionToolCall(rig.World.TenantId, runId, "node1", rig.Tool, "{}"), default);

    /// <summary>Seeds a Running run of a workflow OUTSIDE any project.</summary>
    private static async Task<Guid> UngroupedRunAsync(DefinitionRig rig)
    {
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        var run = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'ungrouped', @U, SYSUTCDATETIME(), NULL);",
            ("@W", workflow), ("@T", rig.World.TenantId), ("@N", FixedTestData.UniqueName("ungrouped")), ("@U", SqlTestSupport.DevUserId));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt) VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@V", version), ("@W", workflow), ("@U", SqlTestSupport.DevUserId));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId) VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME(), @S);",
            ("@R", run), ("@T", rig.World.TenantId), ("@V", version), ("@D", "ungrouped-" + run.ToString("N")), ("@S", rig.World.Author.UserId));
        return run;
    }

    /// <summary>The control: a linked project's call runs.</summary>
    [Fact]
    public async Task LinkedProject_Runs()
    {
        await using var rig = await RigAsync();

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorCode + " " + outcome.ErrorMessage);
    }

    /// <summary>A third project with no link is refused PROJECT_NOT_LINKED with the plain message; nothing is sent: no session (so no lease), no socket.</summary>
    [Fact]
    public async Task ProjectWithNoLink_IsRefused_WithThePlainMessage_AndNothingIsSent()
    {
        await using var rig = await RigAsync();
        var (_, otherRun) = await SeedRunAsync(rig.World, projectId: null);
        var name = await ScalarAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", rig.ConnectionId));

        var outcome = await CallRunAsync(rig, otherRun);

        Assert.True(outcome.Refused);
        Assert.True(outcome.LinkRefused);
        Assert.False(outcome.Retryable);
        Assert.Equal("PROJECT_NOT_LINKED", outcome.ErrorCode);
        Assert.Equal($"This project cannot use {name}. A project admin can link it on the connection's Projects tab.", outcome.ErrorMessage);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>A run outside a project is served only by the NULL-project link, never "any link"; a project run is never served by the NULL-project link.</summary>
    [Fact]
    public async Task UngroupedRun_UsesTheNullProjectLink_AndOnlyThat()
    {
        await using var rig = await RigAsync(); // the rig links ITS project only
        var ungrouped = await UngroupedRunAsync(rig);

        var refused = await CallRunAsync(rig, ungrouped);
        Assert.Equal("PROJECT_NOT_LINKED", refused.ErrorCode);
        Assert.Empty(rig.Server.Requests);

        await SeedLinkAsync(rig.World, rig.ConnectionId, null, "HttpApi", rig.World.Scope("invoke"));
        var allowed = await CallRunAsync(rig, ungrouped);
        Assert.True(allowed.IsOk, allowed.ErrorCode + " " + allowed.ErrorMessage);

        // A different project, with only the NULL-project link in place, is still refused.
        var (_, projectRun) = await SeedRunAsync(rig.World, projectId: null);
        Assert.Equal("PROJECT_NOT_LINKED", (await CallRunAsync(rig, projectRun)).ErrorCode);
    }

    /// <summary>A Selected link refuses an operation it does not list (the message names the operation) and runs a listed one.</summary>
    [Fact]
    public async Task SelectedLink_RefusesAnUnlistedOperation_AndRunsAListedOne()
    {
        await using var unlisted = await RigAsync(link: false);
        await SeedLinkAsync(unlisted.World, unlisted.ConnectionId, unlisted.ProjectId, "HttpApi", unlisted.World.Scope("invoke"), "Selected", new[] { "get_item" });
        var name = await ScalarAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", unlisted.ConnectionId));

        var refused = await unlisted.CallAsync();

        Assert.True(refused.LinkRefused);
        Assert.Equal("OPERATION_NOT_ALLOWED", refused.ErrorCode);
        Assert.Equal($"This project's link to {name} does not allow List.", refused.ErrorMessage); // "List" is the operation's display name in the manifest (the pin is the key "list")
        Assert.Empty(unlisted.Sessions.Opens);
        Assert.Empty(unlisted.Server.Requests);

        await using var listed = await RigAsync(link: false);
        await SeedLinkAsync(listed.World, listed.ConnectionId, listed.ProjectId, "HttpApi", listed.World.Scope("invoke"), "Selected", new[] { "list" });
        var allowed = await listed.CallAsync();
        Assert.True(allowed.IsOk, allowed.ErrorCode + " " + allowed.ErrorMessage);
    }

    /// <summary>A removed link refuses the very next call (the link read is never cached).</summary>
    [Fact]
    public async Task RemovedLink_RefusesTheNextCall()
    {
        await using var rig = await RigAsync();
        Assert.True((await rig.CallAsync()).IsOk);

        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = SYSUTCDATETIME(), RemovedBy = @U WHERE ConnectionId = @C AND RemovedAt IS NULL;", ("@U", rig.Checker), ("@C", rig.ConnectionId));

        var outcome = await rig.CallAsync();
        Assert.True(outcome.LinkRefused);
        Assert.Equal("PROJECT_NOT_LINKED", outcome.ErrorCode);
    }

    /// <summary>A Pending first request is not a link; a Pending change on an approved link leaves the approved revision in force.</summary>
    [Fact]
    public async Task PendingRequestIsNoLink_AndAPendingChangeHasNoEffect()
    {
        await using var pendingOnly = await RigAsync(link: false);
        await SeedLinkAsync(pendingOnly.World, pendingOnly.ConnectionId, pendingOnly.ProjectId, "HttpApi", pendingOnly.World.Scope("invoke"), approved: false);
        Assert.Equal("PROJECT_NOT_LINKED", (await pendingOnly.CallAsync()).ErrorCode);

        await using var rig = await RigAsync();
        var link = Guid.Parse(await ScalarAsync("SELECT LinkId FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C;", ("@C", rig.ConnectionId)));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@R, @L, @T, 2, N'ChangeData', N'Pending', N'Selected', @U);",
            ("@R", Guid.NewGuid()), ("@L", link), ("@T", rig.World.TenantId), ("@U", rig.Maker));
        Assert.True((await rig.CallAsync()).IsOk); // the Approved revision (All) is still the one runs use
    }

    /// <summary>SE-P07: when the connection replaced the login the link names, the call is refused LINK_LOGIN_INVALID with the plain message; re-linking to the new login is valid again.</summary>
    [Fact]
    public async Task LoginReplacedOnTheConnection_IsRefused_AndRelinkingFixesIt()
    {
        await using var rig = await RigAsync();
        await InsertActiveRevisionAsync(rig.World, rig.ConnectionId, Guid.NewGuid(), 2, $"{rig.Server.Origin}/v1", "HttpApi", rig.World.Scope("invoke-2"), 1000, rig.RevisionId);
        var name = await ScalarAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", rig.ConnectionId));

        var refused = await CallRunAsync(rig, rig.RunId);

        Assert.True(refused.LinkRefused);
        Assert.Equal("LINK_LOGIN_INVALID", refused.ErrorCode);
        Assert.Equal($"This project's login for {name} was replaced on the connection; a project admin must choose a login again.", refused.ErrorMessage);
        Assert.Empty(rig.Sessions.Opens);

        await RelinkAsync(rig, rig.World.Scope("invoke-2"));
        // The link now names the connection's own current pair: the gate allows it (the tool version's pair check, CONNECTION_CHANGED, is a separate and later refusal).
        var after = await CallRunAsync(rig, rig.RunId);
        Assert.NotEqual("LINK_LOGIN_INVALID", after.ErrorCode);
        Assert.False(after.LinkRefused);
    }

    /// <summary>A session provider whose Broker lease is denied with a stable code (what HttpCredentialBrokerClient throws for a 403 with a code).</summary>
    private sealed class DenyingSessionProvider : ISessionProvider
    {
        private readonly string _code;

        public DenyingSessionProvider(string code) => _code = code;

        public int Opens { get; private set; }

        public string TargetType => "HttpApi";

        public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct)
        {
            Opens++;
            throw new AgentPlatform.AgentRuntime.Domain.Exceptions.CredentialCheckoutDeniedException("denied", _code);
        }

        public Task CloseAsync(IRuntimeSessionHandle handle) => Task.CompletedTask;
    }

    private static Action<IServiceCollection> DenyWith(DenyingSessionProvider provider) => services =>
    {
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<ISessionProvider>(services);
        services.AddSingleton<ISessionProvider>(provider);
    };

    /// <summary>
    /// build-project-connections R3-B5, SE-R05, SE-R06: the Broker passed every policy check and says the login is not in the vault: the call is refused LOGIN_NOT_IN_VAULT on the link-refusal path (not retried,
    /// flagged LinkRefused so the step fails and the model is never told) with EXACTLY "The login &lt;login name&gt; is not in the vault yet. Ask your vault team to store it at &lt;vault entry name&gt;.", the entry
    /// name built from the link's frozen pair and the run's own tenant (the logical form only); the login name and the entry name are NEVER written to a log line.
    /// </summary>
    [Fact]
    public async Task BrokerLoginNotInVault_IsTheLinkRefusal_WithTheExactPlainMessage_AndNeverLogged()
    {
        var denying = new DenyingSessionProvider("LOGIN_NOT_IN_VAULT");
        await using var rig = await RigAsync(replace: DenyWith(denying));
        var loginName = await ScalarAsync("SELECT Name FROM assets.Assets WHERE TenantId = @T AND CredentialScopeName = @S;", ("@T", rig.World.TenantId), ("@S", rig.World.Scope("invoke")));

        var outcome = await CallRunAsync(rig, rig.RunId);

        Assert.True(outcome.Refused);
        Assert.True(outcome.LinkRefused);
        Assert.False(outcome.Retryable);
        Assert.Equal("LOGIN_NOT_IN_VAULT", outcome.ErrorCode);
        var entry = $"credentials/{rig.World.TenantId:D}/httpapi/{rig.World.Scope("invoke")}";
        Assert.Equal($"The login {loginName} is not in the vault yet. Ask your vault team to store it at {entry}.", outcome.ErrorMessage);
        Assert.Equal(1, denying.Opens);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(loginName, StringComparison.Ordinal) || line.Contains(entry, StringComparison.Ordinal) || line.Contains("httpapi/" + rig.World.Scope("invoke"), StringComparison.Ordinal));
    }

    /// <summary>With CredentialLogins:VaultEntryForm = DynamicRole the entry shown is the role name (SE-R01): t&lt;tenant, 32 hex digits&gt;_&lt;target&gt;_&lt;scope&gt;.</summary>
    [Fact]
    public async Task BrokerLoginNotInVault_WithTheDynamicForm_ShowsTheRoleName()
    {
        var denying = new DenyingSessionProvider("LOGIN_NOT_IN_VAULT");
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)), configure: new Dictionary<string, string?> { ["CredentialLogins:VaultEntryForm"] = "DynamicRole" }, replace: DenyWith(denying));
        var loginName = await ScalarAsync("SELECT Name FROM assets.Assets WHERE TenantId = @T AND CredentialScopeName = @S;", ("@T", rig.World.TenantId), ("@S", rig.World.Scope("invoke")));

        var outcome = await CallRunAsync(rig, rig.RunId);

        Assert.Equal("LOGIN_NOT_IN_VAULT", outcome.ErrorCode);
        Assert.Equal($"The login {loginName} is not in the vault yet. Ask your vault team to store it at t{rig.World.TenantId:N}_httpapi_{rig.World.Scope("invoke")}.", outcome.ErrorMessage);
    }

    /// <summary>Any OTHER Broker denial code that is not a link code is not turned into a link refusal (the generic credential failure stays).</summary>
    [Fact]
    public async Task AnotherBrokerDenial_IsNotALinkRefusal()
    {
        var denying = new DenyingSessionProvider("SOMETHING_ELSE");
        await using var rig = await RigAsync(replace: DenyWith(denying));

        var outcome = await CallRunAsync(rig, rig.RunId);

        Assert.False(outcome.LinkRefused);
        Assert.Equal("credential_unavailable", outcome.ErrorCode);
    }

    /// <summary>The fake relational runtime: counts calls.</summary>
    private sealed class CountingRelational : IRelationalToolRuntime
    {
        public int Calls { get; private set; }

        public Task<RelationalToolOutcome> RunAsync(RelationalToolCall call, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new RelationalToolOutcome("{}", null, null, false));
        }
    }

    /// <summary>The fake browser runtime: counts calls.</summary>
    private sealed class CountingBrowser : IBrowserToolRuntime
    {
        public int Calls { get; private set; }

        public Task<BrowserToolOutcome> RunAsync(BrowserToolCall call, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(BrowserToolOutcome.Refuse("X"));
        }
    }

    private static ToolVersionDefinition PinnedTool(string connectorType, string operationKey, string definitionOperation, Guid connectionId) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, "pinned_tool", "d", 1, AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Published,
        connectorType, "{}", "{\"type\":\"object\"}", AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.Write,
        null, null, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        ConnectorOperationKey: operationKey, OperationStatus: "Available", ConnectorHasAvailableOperation: true,
        ConnectorDefinitionVersionId: Guid.NewGuid(), ConnectionId: connectionId, DefinitionOperationKey: definitionOperation);

    /// <summary>The gate runs FIRST: a refusal reaches neither the Relational nor the Browser dispatch, and the pinned operation key is passed to the gate; an allow reaches the engine runtime.</summary>
    [Fact]
    public async Task TheGate_RunsBeforeTheRelationalAndBrowserDispatch()
    {
        var gate = new ScriptedLinkGate { Result = ProjectLinkGateResult.NotLinked, ConnectionName = "ERP database" };
        var relational = new CountingRelational();
        var browser = new CountingBrowser();
        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, gate, NullLogger<DefinitionToolRuntime>.Instance, relational: relational, browser: browser);
        var tenant = Guid.NewGuid();
        var run = Guid.NewGuid();
        var sql = PinnedTool("Relational", "query", "list_invoices", Guid.NewGuid());
        var click = PinnedTool("BrowserAutomation", "click", "click", Guid.NewGuid());

        var relationalOutcome = await runtime.RunAsync(new DefinitionToolCall(tenant, run, "n1", sql, "{}"), default);
        var browserOutcome = await runtime.RunAsync(new DefinitionToolCall(tenant, run, "n2", click, "{}"), default);

        Assert.True(relationalOutcome.LinkRefused);
        Assert.True(browserOutcome.LinkRefused);
        Assert.Equal("This project cannot use ERP database. A project admin can link it on the connection's Projects tab.", relationalOutcome.ErrorMessage);
        Assert.Equal(0, relational.Calls);
        Assert.Equal(0, browser.Calls);
        Assert.Equal(2, gate.Calls);
        Assert.Equal("click", gate.LastOperationKey);

        gate.Result = ProjectLinkGateResult.Allowed;
        var allowed = await runtime.RunAsync(new DefinitionToolCall(tenant, run, "n1", sql, "{}"), default);
        Assert.True(allowed.IsOk);
        Assert.Equal(1, relational.Calls);
    }

    /// <summary>The ScriptedLinkGate maps each refusal to its code and plain message.</summary>
    [Theory]
    [InlineData(ProjectLinkGateResult.NotLinked, "PROJECT_NOT_LINKED", "This project cannot use ERP database. A project admin can link it on the connection's Projects tab.")]
    [InlineData(ProjectLinkGateResult.LoginInvalid, "LINK_LOGIN_INVALID", "This project's login for ERP database was replaced on the connection; a project admin must choose a login again.")]
    public async Task EachRefusal_HasItsCodeAndPlainMessage(ProjectLinkGateResult result, string code, string message)
    {
        var gate = new ScriptedLinkGate { Result = result, ConnectionName = "ERP database" };
        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, gate, NullLogger<DefinitionToolRuntime>.Instance, relational: new CountingRelational());

        var outcome = await runtime.RunAsync(new DefinitionToolCall(Guid.NewGuid(), Guid.NewGuid(), "n1", PinnedTool("Relational", "query", "q", Guid.NewGuid()), "{}"), default);

        Assert.True(outcome.LinkRefused);
        Assert.Equal(code, outcome.ErrorCode);
        Assert.Equal(message, outcome.ErrorMessage);
    }

    // ------------------------------------------------------------------ the failure semantics through the real harness and executors

    private sealed class FakeBrowserRuntime : IBrowserToolRuntime
    {
        public List<string> Calls { get; } = new();

        public Task<BrowserToolOutcome> RunAsync(BrowserToolCall call, CancellationToken cancellationToken)
        {
            Calls.Add(call.OperationKey);
            return Task.FromResult(BrowserToolOutcome.Refuse("X"));
        }
    }

    private sealed class ScriptedModel : ILlmClient
    {
        private readonly IReadOnlyList<LlmResponse> _script;

        public ScriptedModel(IReadOnlyList<LlmResponse> script) => _script = script;

        /// <summary>The logical tool names the script uses, mapped to the unique names the world gave the tools.</summary>
        public Dictionary<string, string> Names { get; } = new();

        public int CallCount { get; private set; }

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            var index = Math.Min(CallCount, _script.Count - 1);
            CallCount++;
            var response = _script[index];
            if (response.RawToolCallPayload is { } payload)
            {
                // The test tools carry names unique to the world (tools are unique per tenant and the shared tenants keep them), so the scripted calls are renamed to them.
                foreach (var (logical, unique) in Names)
                {
                    payload = payload.Replace("\"name\":\"" + logical + "\"", "\"name\":\"" + unique + "\"", StringComparison.Ordinal);
                }

                response = response with { RawToolCallPayload = payload };
            }

            return Task.FromResult(response);
        }
    }

    /// <summary>Lays a pinned browser connection over the test tools (the catalog has no Browser operation rows in this test's world).</summary>
    private sealed class PinReader : IToolCatalogReader
    {
        private readonly IToolCatalogReader _inner;

        public PinReader(IToolCatalogReader inner) => _inner = inner;

        public async Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken) =>
            (await _inner.GetVersionsAsync(tenantId, toolVersionIds, cancellationToken).ConfigureAwait(false)).Select(t => t with
            {
                ConnectorType = "BrowserAutomation", ConnectorOperationKey = "click", DefinitionOperationKey = "click", OperationStatus = "Available", ConnectorHasAvailableOperation = true,
                ConnectorDefinitionVersionId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), CredentialTargetType = null, CredentialScopeName = null,
            }).ToList();

        public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => _inner.ListAsync(tenantId, projectId, cancellationToken);

        public Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) => _inner.GetToolAsync(tenantId, toolId, cancellationToken);

        public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken) => _inner.ListAsync(tenantId, projectId, includeArchived, cancellationToken);

        public Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken) =>
            _inner.ListPageAsync(tenantId, projectId, includeArchived, page, pageSize, cancellationToken);

        public Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) =>
            _inner.FindAgentVersionsPinningToolAsync(tenantId, toolId, cancellationToken);
    }

    /// <summary>An agent step whose tool the project may not use FAILS: Validation (not retried), the plain message, the model called once and never told, the call recorded, nothing reached the engine.</summary>
    [Fact]
    public async Task AgentStep_WithALinkRefusal_FailsValidation_TheModelIsNotToldAndNothingIsRetried()
    {
        var model = new ScriptedModel(new[]
        {
            new LlmResponse(null, "[{\"id\":\"c0\",\"name\":\"open_browser\",\"argumentsJson\":\"{}\"},{\"id\":\"c1\",\"name\":\"open_browser\",\"argumentsJson\":\"{}\"}]", new TokenUsage(5, 5), false),
            new LlmResponse(null, "[{\"id\":\"s1\",\"name\":\"submit_result\",\"argumentsJson\":\"{\\\"status\\\":\\\"needs_review\\\",\\\"result\\\":{\\\"text\\\":\\\"x\\\"},\\\"summary\\\":\\\"y\\\"}\"}]", new TokenUsage(5, 5), false),
        });
        var runtime = new FakeBrowserRuntime();
        var gate = new ScriptedLinkGate { Result = ProjectLinkGateResult.NotLinked, ConnectionName = "Portal" };
        var world = await CreateWorldAsync();
        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(new RecordingConnectorRegistry());
                services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
                services.AddSingleton<ILlmClient>(model);
                services.AddSingleton<IBrowserToolRuntime>(runtime);
                services.AddSingleton<IProjectConnectionLinkGate>(gate);
                services.AddScoped<IToolCatalogReader>(sp => new PinReader(ActivatorUtilities.CreateInstance<ToolCatalogReader>(sp)));
            });
        await using var providerScope = provider;
        var executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        model.Names["open_browser"] = world.ToolName("open_browser");
        var (_, openVersion) = await CreateToolAsync(world, "open_browser", "{\"url\":\"https://example.test/api\"}", "{\"type\":\"object\",\"properties\":{}}", scope: null);
        var (agentId, versionId) = await CreateAgentAsync(world, "You drive a browser.", null, 6, 8000, new[] { openVersion }, outputSchemaJson: ResultEnvelopeSchema.TextResultSchemaJson);
        var runId = await SeedRunAsync(world.TenantId);

        var result = await executor.ExecuteAsync(Context(runId, world.TenantId, agentId, versionId, "Open the portal."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal("This project cannot use Portal. A project admin can link it on the connection's Projects tab.", result.ErrorMessage);
        Assert.Equal(1, model.CallCount);
        Assert.Empty(runtime.Calls);
        Assert.Equal(1, gate.Calls); // the second call of the response never ran
        var call = JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("toolCalls").EnumerateArray().Single();
        Assert.Equal(world.ToolName("open_browser"), call.GetProperty("toolName").GetString());
        Assert.Equal("refused", call.GetProperty("outcome").GetString()); // a link refusal sent nothing, so the Harness records it as refused
        Assert.Contains("PROJECT_NOT_LINKED", result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("needs_review", result.OutputPayloadJson, StringComparison.Ordinal);
    }

    /// <summary>A tool.run step the project may not run fails Validation with the same plain message and the stable code in its output.</summary>
    [Fact]
    public async Task ToolRunStep_WithALinkRefusal_FailsValidation_WithThePlainMessage()
    {
        await using var rig = await RigAsync(link: false);
        var executor = rig.Provider.GetServices<INodeExecutor>().OfType<ToolRunNodeExecutor>().Single();
        var name = await ScalarAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", rig.ConnectionId));
        var context = new NodeContext(rig.RunId, rig.World.TenantId, "run1", "tool.run",
            new Dictionary<string, string> { ["ToolId"] = rig.ToolId.ToString(), ["ToolVersionId"] = rig.ToolVersionId.ToString(), ["Arguments"] = "{}" },
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

        var result = await executor.ExecuteAsync(context, default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal($"This project cannot use {name}. A project admin can link it on the connection's Projects tab.", result.ErrorMessage);
        Assert.Equal("PROJECT_NOT_LINKED", JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString());
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    // ------------------------------------------------------------------ the real Broker

    private static Action<IServiceCollection> RunnerAudit() => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
    };

    private static async Task<List<string>> RowsAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new Microsoft.Data.SqlClient.SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    /// <summary>Through the REAL Credential Broker process: the lease is issued for the project LINK's login (a pair the connection itself never used), the upstream sees that login's value, the lease record
    /// and the delivery audit hold the issued pair and the link; a project with no link requests no lease at all.</summary>
    [Fact]
    public async Task RealBroker_IssuesTheLinksLogin_AndAnUnlinkedProjectRequestsNoLease()
    {
        const string loginValue = "link-login-key-5e2f91c07d3b";
        const string loginValueB = "link-login-key-b-90a4c6e1d2f7";
        var world = await CreateWorldAsync();
        var scope = world.Scope("invoke");
        var loginA = world.Scope("project-login"); // the pairs are unique to this world: Test Main is shared and the Broker binds a scope to its approved destinations
        var loginB = world.Scope("project-login-b");
        await using var broker = await SecretServingBrokerProcess.StartAsync(
            world.TenantId,
            new[] { ("HttpApi", loginA, JsonSerializer.Serialize(new { apiKey = loginValue })), ("HttpApi", loginB, JsonSerializer.Serialize(new { apiKey = loginValueB })) });
        var headerAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };
        await using var rig = await CreateAsync(
            (c, seen) => seen.Headers.TryGetValue("X-Api-Key", out var key) && (key == loginValue || key == loginValueB) ? LoopbackServer.WriteAsync(c, 200, "application/json", Items(1)) : LoopbackServer.WriteAsync(c, 401, "application/problem+json", "{\"status\":401}"),
            scope: scope, auth: headerAuth, useRealSessions: true, basePath: "/api/v1", listPath: "/vendors", link: false, existingWorld: world,
            configure: new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress }, replace: RunnerAudit());
        // The Broker authorizes a scope only when the run's workflow version declared it (promotion does this in production): the requested pair is the connection's own.
        await ExecAsync(
            "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'HttpApi', @S FROM execution.RunHistory WHERE RunId = @R;", ("@R", rig.RunId), ("@S", scope));
        var (link, revision) = await SeedLinkAsync(rig.World, rig.ConnectionId, rig.ProjectId, "HttpApi", loginA);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorCode + " " + outcome.ErrorMessage);
        Assert.Equal(loginValue, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        var lease = Assert.Single(await RowsAsync("SELECT TargetType, ScopeName, RevokedAt FROM security.CredentialLeases WHERE RunId = @R", ("@R", rig.RunId)));
        Assert.StartsWith("HttpApi|" + loginA + "|", lease, StringComparison.Ordinal);
        Assert.False(lease.EndsWith("|null", StringComparison.Ordinal), "the lease was not revoked at step end");
        var delivery = Assert.Single(await RowsAsync("SELECT ScopeName, JSON_VALUE(Attributes, '$.linkId'), JSON_VALUE(Attributes, '$.linkRevisionId') FROM audit.AuditEvents WHERE RunId = @R AND EventType = N'runner.connector.secret-delivered'", ("@R", rig.RunId)));
        Assert.Equal($"{loginA}|{link:D}|{revision:D}", delivery);
        var grant = Assert.Single(await RowsAsync("SELECT ScopeName, JSON_VALUE(Attributes, '$.requestedScopeName'), JSON_VALUE(Attributes, '$.linkId') FROM audit.AuditEvents WHERE RunId = @R AND EventType = N'broker.lease.granted'", ("@R", rig.RunId)));
        Assert.Equal($"{loginA}|{scope}|{link:D}", grant);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(loginValue, StringComparison.Ordinal));

        // QA-P05: a SECOND linked project of the same connection (its own login) is issued ITS login: the upstream sees two different values, one per run, and each run has its own lease row.
        var (projectB, runB) = await SeedRunAsync(world, projectId: null);
        await ExecAsync(
            "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'HttpApi', @S FROM execution.RunHistory WHERE RunId = @R;", ("@R", runB), ("@S", scope));
        var (linkB, revisionB) = await SeedLinkAsync(rig.World, rig.ConnectionId, projectB, "HttpApi", loginB);
        var outcomeB = await CallRunAsync(rig, runB);
        Assert.True(outcomeB.IsOk, outcomeB.ErrorCode + " " + outcomeB.ErrorMessage);
        Assert.Equal(new[] { loginValue, loginValueB }, rig.Server.Requests.Select(r => r.Headers["X-Api-Key"]).ToArray());
        Assert.NotEqual(link, linkB);
        var leaseB = Assert.Single(await RowsAsync("SELECT TargetType, ScopeName FROM security.CredentialLeases WHERE RunId = @R", ("@R", runB)));
        Assert.Equal("HttpApi|" + loginB, leaseB);
        Assert.Equal("HttpApi|" + loginA, (await RowsAsync("SELECT TargetType, ScopeName FROM security.CredentialLeases WHERE RunId = @R", ("@R", rig.RunId))).Single());
        var deliveryB = Assert.Single(await RowsAsync("SELECT ScopeName, JSON_VALUE(Attributes, '$.linkId'), JSON_VALUE(Attributes, '$.linkRevisionId') FROM audit.AuditEvents WHERE RunId = @R AND EventType = N'runner.connector.secret-delivered'", ("@R", runB)));
        Assert.Equal($"{loginB}|{linkB:D}|{revisionB:D}", deliveryB);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(loginValueB, StringComparison.Ordinal));

        // A project with no link: refused at the Runner; no lease row, no request to the upstream.
        var (_, otherRun) = await SeedRunAsync(world, projectId: null);
        var requestsBefore = rig.Server.Requests.Count;
        var refused = await CallRunAsync(rig, otherRun);
        Assert.Equal("PROJECT_NOT_LINKED", refused.ErrorCode);
        Assert.True(refused.LinkRefused);
        Assert.Equal(requestsBefore, rig.Server.Requests.Count);
        Assert.Empty(await RowsAsync("SELECT LeaseId FROM security.CredentialLeases WHERE RunId = @R", ("@R", otherRun)));
    }
}
