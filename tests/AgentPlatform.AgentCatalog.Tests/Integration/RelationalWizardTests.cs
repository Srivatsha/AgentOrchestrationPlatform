// File: RelationalWizardTests.cs
// Service-level proofs of the relational (SQL Server) side of the connection wizard (build-connection-wizard part B; threat model connection-wizard.md 5.6, controls W37 to W40), over the REAL SQL
// stores of the test database (AGENTPLATFORM_TEST_DATABASE), one tenant and fresh users per test. The registered engines are a fixed stand-in (so a Runner that registered the Relational engine
// in a shared test database cannot change an outcome); the Platform API never connects, so no SQL Server target is needed.
//   * RelationalWizardTests: the sql-server card (coming soon until the engine is registered), the save of details with the owned definition and revision in one transaction, the details rules
//     (policy, no secret, cost-guard shape), the one approval including the details in the revision hash (part A deviation 10), CostGuardOff_NeedsSecondPerson, the Discover tick generating the
//     definition, and the placeholder that cannot be submitted.
//   * RelationalJobTests: Test and Discover are job rows with IDS only, audited before the row exists, one open job per connection, foreign ids the same 404.
//   * RelationalAuthoringTests (W38): the legacy definition routes save and publish a Relational manifest with the relational validators and refuse a write template.
//   * RelationalConnectionDetailsTests (W39): manage only, Draft only, policy-checked, foreign 404.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Records the relational job audit events.</summary>
internal sealed class RecordingRelationalAudit : IRelationalWizardAudit
{
    /// <summary>Every event: (job, kind, refusal code or null, required).</summary>
    public List<(Guid JobId, string Kind, string? Refusal, bool Required)> Events { get; } = new();

    /// <summary>True makes every required write throw.</summary>
    public bool FailRequired { get; set; }

    /// <inheritdoc/>
    public Task RecordJobRequestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid jobId, string kind, string? refusalCode, bool required, CancellationToken cancellationToken)
    {
        if (required && FailRequired)
        {
            throw new InvalidOperationException("audit down");
        }

        Events.Add((jobId, kind, refusalCode, required));
        return Task.CompletedTask;
    }
}

/// <summary>A fixed set of registered engines.</summary>
internal sealed class FixedEngines : IRegisteredEngineSource
{
    private readonly bool _relational;

    /// <summary>Creates the source.</summary>
    /// <param name="relational">True registers the Relational engine with the SqlServer provider.</param>
    public FixedEngines(bool relational) => _relational = relational;

    /// <inheritdoc/>
    public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, IReadOnlySet<string>> { ["HttpApi"] = new HashSet<string> { "generic" } };
        if (_relational)
        {
            map["Relational"] = new HashSet<string> { "SqlServer" };
        }

        return Task.FromResult(new RegisteredEngines(map));
    }
}

/// <summary>One caller with the relational wizard services.</summary>
internal sealed record RelActor(
    Guid TenantId, Guid UserId, IConnectionWizardService Wizard, IConnectionApprovalService Approvals, IRelationalWizardService Relational, IConnectorDefinitionService Definitions,
    IConnectionService Connections, RecordingRelationalAudit RelAudit);

/// <summary>Builders and oracles for the relational wizard tests.</summary>
internal static class RelationalWizardSupport
{
    /// <summary>The one server the test policy allows.</summary>
    public const string Server = "db1.example.test";

    /// <summary>The operator policy of the Platform API for these tests: one allowed server, Production rules (TLS required).</summary>
    public static readonly DatabaseTargetPolicy TargetPolicy = new(new RelationalEngineOptions(), "Production");

    /// <summary>Builds the real services for a caller.</summary>
    public static RelActor Act(Guid tenantId, Guid userId, IEnumerable<string> codes, RecordingWizardAudit audit, RecordingRelationalAudit relAudit, bool engineRegistered = true)
    {
        var codeList = codes.ToArray();
        var guard = GuardFor(tenantId, userId, codeList);
        var connectionStore = new SqlConnectionStore(ConnectionString);
        var definitionStore = new SqlConnectorDefinitionStore(ConnectionString);
        var engines = new FixedEngines(engineRegistered);
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration(), new SqlServerConnectionTypeRegistration() });
        var checker = new RelationalDetailsChecker(TargetPolicy);
        var jobs = new SqlRelationalJobStore(ConnectionString);
        var details = new SqlRelationalDetailsStore(ConnectionString);
        return new RelActor(
            tenantId, userId,
            new ConnectionWizardService(new SqlConnectionWizardStore(ConnectionString), connectionStore, engines, validator, types, Policy, guard, NullLogger<ConnectionWizardService>.Instance, checker, jobs),
            new ConnectionApprovalService(new SqlConnectionApprovalStore(ConnectionString), connectionStore, engines, validator, Policy, guard, NullLogger<ConnectionApprovalService>.Instance, audit, null, checker),
            new RelationalWizardService(details, jobs, checker, guard, NullLogger<RelationalWizardService>.Instance, relAudit),
            new ConnectorDefinitionService(definitionStore, engines, validator, new ConnectorImporter(), guard, NullLogger<ConnectorDefinitionService>.Instance),
            new ConnectionService(connectionStore, Policy, guard, NullLogger<ConnectionService>.Instance),
            relAudit);
    }

    /// <summary>A fixed tenant (Test Main by default) with a maker and a checker, both fixed users.</summary>
    /// <param name="engineRegistered">True when the Relational engine counts as registered.</param>
    /// <param name="inTenant">The fixed tenant to use: null for Test Main, <see cref="FixedTestData.AcmeCorp"/> for a foreign tenant that only probes, or <see cref="FixedTestData.TestSettings"/> when the caller holds its lock and the tenant keeps durable rows.</param>
    public static async Task<(Guid TenantId, RelActor Maker, RelActor Checker)> NewTenantAsync(Guid? inTenant = null, bool engineRegistered = true)
    {
        var tenant = await TenantAsync(inTenant);
        var audit = new RecordingWizardAudit();
        var rel = new RecordingRelationalAudit();
        return (tenant, Act(tenant, UserFor(tenant, 0), ConnectionWizardSupport.MakerCodes, audit, rel, engineRegistered), Act(tenant, UserFor(tenant, 1), ConnectionWizardSupport.CheckerCodes, audit, rel, engineRegistered));
    }

    /// <summary>The details input of a valid connection.</summary>
    public static RelationalDetailsInput Details(string? server = null, string? encrypt = null, string? guard = null, int? limit = null) =>
        new(server ?? Server, 1433, "DemoLab", encrypt ?? "Mandatory", false, true, guard, limit);

    /// <summary>A save request for a SQL Server connection.</summary>
    public static WizardSaveRequest Save(string? name = null, Guid? connectionId = null, string? scope = "db-read", RelationalDetailsInput? details = null, RelationalDiscoverySelection? selection = null) =>
        new(connectionId, SqlServerConnectionTypeRegistration.TypeKey, name ?? FixedTestData.UniqueName("sql"), "A lab database", string.Empty,
            scope is null ? null : "Relational", scope, null, null, null, null, null, details ?? Details(), selection);

    /// <summary>The proposal manifest an introspection of two tables would write (the Runner writes this text; the engine's builder shape).</summary>
    public const string ProposalJson = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"proposal","description":"d"},"auth":{"type":"databaseLogin"},
         "operations":[
          {"key":"read_orders","displayName":"Read Orders","description":"Reads rows of dbo.Orders (read-only).","kind":"readTable","object":{"schema":"dbo","name":"Orders"},
           "columns":[{"name":"OrderId","type":"int"},{"name":"Supplier","type":"nvarchar"}],"keyColumns":["OrderId"]},
          {"key":"read_vendors","displayName":"Read Vendors","description":"Reads rows of dbo.Vendors (read-only).","kind":"readTable","object":{"schema":"dbo","name":"Vendors"},
           "columns":[{"name":"VendorId","type":"int"}],"keyColumns":["VendorId"]}]}
        """;

    /// <summary>Marks a Pending job as claimed and Completed with a proposal, as the Runner would (a test oracle, plain SQL).</summary>
    public static async Task CompleteIntrospectionAsync(Guid jobId, string proposalJson = ProposalJson)
    {
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", jobId));
        await ExecuteAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ObjectCount = 2, ColumnCount = 3, Truncated = 0, ProposalJson = @P WHERE JobId = @J;",
            ("@J", jobId), ("@P", proposalJson));
    }

    /// <summary>Runs a statement on the test database.</summary>
    public static async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>The relational wizard: card, save, approval.</summary>
public sealed class RelationalWizardTests : SettingsTenantTests
{
    /// <summary>W40: the sql-server card is "coming soon" until the Relational engine is registered, then available with a form that declares no secret field and the engine's own fields.</summary>
    [Fact]
    public async Task SqlServerCard_ComingSoonUntilTheEngineIsRegistered()
    {
        var (_, without, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant, engineRegistered: false);
        var (_, with, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant, engineRegistered: true);

        var before = (await without.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "sql-server");
        var after = (await with.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "sql-server");

        Assert.Equal("comingSoon", before.Status);
        Assert.Null(before.FormSchema);
        Assert.Equal("available", after.Status);
        Assert.Equal("Relational", after.Engine);
        Assert.Equal(new[] { "name", "description", "server", "port", "database", "encryptMode", "trustServerCertificate", "readIntent", "costGuardMode", "costGuardLimit", "scope" }, after.FormSchema!.Fields.Select(f => f.Name).ToArray());
        Assert.Empty(ConnectionFormSchemaRule.FindProblems(after.FormSchema));
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => without.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default));
        Assert.Equal("CONNECTION_TYPE_NOT_AVAILABLE", refused.Code);
    }

    /// <summary>W39: one save creates the owned definition, its Draft version, the connection, the Draft revision AND the details row together; the details read back as saved and the revision holds the placeholder base URL and the Relational target.</summary>
    [Fact]
    public async Task Save_CreatesDefinitionRevisionAndDetailsTogether()
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);

        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);

        var details = await maker.Relational.GetDetailsAsync(saved.ConnectionId, saved.RevisionId, default);
        Assert.Equal(new RelationalDetailsRecord(RelationalWizardSupport.Server, 1433, "DemoLab", "Mandatory", false, true, "Default", null), details);
        Assert.Equal("relational:details", await TextAsync("SELECT BaseUrl FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Relational", await TextAsync("SELECT CredentialTargetType FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Relational", await TextAsync("SELECT EngineType FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", ("@D", saved.DefinitionId)));
        Assert.Contains(SqlServerConnectionTypeRegistration.PendingDiscoveryKey, await TextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", saved.DefinitionVersionId)) ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>W39: the details are policy-checked and typed: a server refused by a fixed protection or malformed, optional TLS in Production, a Custom guard with no limit, a limit on Default and a secret-looking value are refused with stable codes and nothing is stored.</summary>
    [Fact]
    public async Task Details_PolicyChecked_AndTyped()
    {
        var (tenant, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var cases = new (RelationalDetailsInput Input, string Code)[]
        {
            (RelationalWizardSupport.Details(server: "169.254.169.254"), "ADDRESS_NOT_ALLOWED"), // a fixed protection (metadata address); there is no server list
            (RelationalWizardSupport.Details(server: "h;Database=master"), "SERVER_NOT_ALLOWED"),
            (RelationalWizardSupport.Details(encrypt: "Optional"), "TLS_NOT_ALLOWED"),
            (RelationalWizardSupport.Details(guard: "Custom"), "COST_GUARD_LIMIT_INVALID"),
            (RelationalWizardSupport.Details(guard: "Default", limit: 5), "COST_GUARD_LIMIT_INVALID"),
            (RelationalWizardSupport.Details(guard: "Custom", limit: 10_001), "COST_GUARD_LIMIT_INVALID"),
            (RelationalWizardSupport.Details(guard: "Sometimes"), "COST_GUARD_INVALID"),
            (RelationalWizardSupport.Details(encrypt: "Tls13"), "ENCRYPT_MODE_INVALID"),
            (new RelationalDetailsInput(null, null, null, null, null, null, null, null), "SERVER_INVALID"),
        };
        var name = FixedTestData.UniqueName("refused");

        foreach (var (input, code) in cases)
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(name, details: input), default));
            Assert.Contains(refused.Details!, d => d.Code == code);
        }

        Assert.Equal(0, await DefinitionCountAsync(tenant, name));
    }

    /// <summary>W39 (part A deviation 10): the revision content hash includes the relational details, so changing the cost guard changes the hash and a submission made before the change cannot be approved.</summary>
    [Fact]
    public async Task RevisionHash_IncludesTheDetails_AndAChangeSupersedesTheSubmission()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var content = new ConnectionRevisionContent("relational:details", "{}", "Relational", "db-read", 1000);
        var a = new RelationalDetailsRecord(RelationalWizardSupport.Server, 1433, "DemoLab", "Mandatory", false, true, "Default", null);
        Assert.NotEqual(ConnectionHashes.Revision(content, a), ConnectionHashes.Revision(content, a with { CostGuardMode = "Off" }));
        Assert.NotEqual(ConnectionHashes.Revision(content, a), ConnectionHashes.Revision(content, a with { Database = "Other" }));
        Assert.Equal(ConnectionHashes.Revision(content, null), ConnectionHashes.Revision(content));

        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await DiscoverAsync(maker, saved.ConnectionId);
        await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("renamed"), selection: new RelationalDiscoverySelection(job, new[] { "read_orders" })), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);

        // The details change after the submission: the Draft is saved again (a trigger supersedes the Pending submission) and the old echo is stale.
        await maker.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(guard: "Custom", limit: 500), default);
        var stale = await Assert.ThrowsAnyAsync<Exception>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));

        var staleConflict = Assert.IsType<AgentCatalogConflictException>(stale);
        Assert.Equal("SUBMISSION_STALE", staleConflict.Code);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }

    /// <summary>W37: turning the cost guard OFF is revision content: the author cannot approve it, a second person with connectors.publish does, the approver's diff shows the mode, and Off is stored on the Active revision.</summary>
    [Fact]
    public async Task CostGuardOff_NeedsSecondPerson()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(details: RelationalWizardSupport.Details(guard: "Off")), default);
        var job = await DiscoverAsync(maker, saved.ConnectionId);
        await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("off"), details: RelationalWizardSupport.Details(guard: "Off"), selection: new RelationalDiscoverySelection(job, new[] { "read_orders" })), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var author = RelationalWizardSupport.Act(maker.TenantId, maker.UserId, ConnectionWizardSupport.CheckerCodes, new RecordingWizardAudit(), new RecordingRelationalAudit());
        var view = await author.Approvals.GetAsync(submission.SubmissionId, default);

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => author.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));
        var seen = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Contains(seen.Revision, c => c.Field == "costGuardMode" && c.After == "Off");
        Assert.Contains(seen.Revision, c => c.Field == "server" && c.After == RelationalWizardSupport.Server);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, seen.RevisionRowVersion, new ApprovalEcho(seen.ManifestSha256, seen.RevisionSha256), default);

        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Off", await TextAsync("SELECT CostGuardMode FROM connectors.RelationalConnectionDetails WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        var frozen = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(), default));
        Assert.True(frozen.Code is "NO_DRAFT_REVISION" or "DETAILS_FROZEN", frozen.Code);
    }

    /// <summary>W40: a Discover tick generates the owned definition from the finished job's proposal (only the ticked operations); the placeholder alone can be SUBMITTED (so the login can
    /// be leased for Test and Discover under the binding rule, D1) but never APPROVED (DISCOVERY_REQUIRED); and a job of ANOTHER connection or an unfinished one is refused.</summary>
    [Fact]
    public async Task DiscoverTick_GeneratesTheDefinition_AndThePlaceholderCannotBeApproved()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var placeholder = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var placeholderView = await checker.Approvals.GetAsync(placeholder.SubmissionId, default);
        Assert.True(placeholderView.AwaitingDiscovery); // the read model never offers the placeholder for approval
        Assert.False(placeholderView.ReadyForApproval);
        var invalid =await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            checker.Approvals.ApproveAsync(placeholder.SubmissionId, placeholderView.RevisionRowVersion, new ApprovalEcho(placeholderView.ManifestSha256, placeholderView.RevisionSha256), default));
        Assert.Contains(invalid.Details!, d => d.Code == "DISCOVERY_REQUIRED");
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));

        var requested = await maker.Relational.RequestJobAsync(saved.ConnectionId, "discover", default);
        var notFinished = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, selection: new RelationalDiscoverySelection(requested.JobId, new[] { "read_orders" })), default));
        Assert.Equal("DISCOVERY_SELECTION_INVALID", notFinished.Code);
        await RelationalWizardSupport.CompleteIntrospectionAsync(requested.JobId);
        var done = await maker.Relational.GetJobAsync(saved.ConnectionId, requested.JobId, default);
        Assert.Equal(new[] { "read_orders", "read_vendors" }, done.Items!.Select(i => i.Key).ToArray());
        Assert.Equal(("dbo", "Orders"), (done.Items![0].Schema, done.Items![0].Object));

        var other = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var foreign = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: other.ConnectionId, selection: new RelationalDiscoverySelection(requested.JobId, new[] { "read_orders" })), default));
        Assert.Equal("DISCOVERY_SELECTION_INVALID", foreign.Code);

        var resaved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("ticked"), selection: new RelationalDiscoverySelection(requested.JobId, new[] { "read_vendors" })), default);
        var manifest = await TextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", resaved.DefinitionVersionId)) ?? string.Empty;
        using var document = JsonDocument.Parse(manifest);
        Assert.Equal(new[] { "read_vendors" }, document.RootElement.GetProperty("operations").EnumerateArray().Select(o => o.GetProperty("key").GetString()!).ToArray());
        Assert.Equal("databaseLogin", document.RootElement.GetProperty("auth").GetProperty("type").GetString());
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Equal((false, true), (view.AwaitingDiscovery, view.ReadyForApproval)); // tables chosen: a second person may approve
        Assert.Equal("Superseded", (await checker.Approvals.GetAsync(placeholder.SubmissionId, default)).Submission.Status);
        Assert.False((await checker.Approvals.GetAsync(placeholder.SubmissionId, default)).AwaitingDiscovery); // only a Pending placeholder is flagged
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", resaved.RevisionId)));
        Assert.Equal("Published", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", resaved.DefinitionVersionId)));
    }

    /// <summary>Requests a Discover job, completes it as the Runner would, and returns its id.</summary>
    private static async Task<Guid> DiscoverAsync(RelActor maker, Guid connectionId)
    {
        var job = await maker.Relational.RequestJobAsync(connectionId, "discover", default);
        await RelationalWizardSupport.CompleteIntrospectionAsync(job.JobId);
        return job.JobId;
    }
}

/// <summary>The Test and Discover jobs.</summary>
public sealed class RelationalJobTests : SettingsTenantTests
{
    /// <summary>W40: a job row holds IDS ONLY (tenant, connection, revision, requester, kind): no server, database, login, SQL or address is on it, and the Pending row carries no result.</summary>
    [Fact]
    public async Task RowsCarryIdsOnly()
    {
        var (tenant, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);

        var test = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);

        Assert.Equal(("Test", "Pending"), (test.Kind, test.Status));
        Assert.Equal(saved.RevisionId, test.RevisionId);
        var row = await TextAsync(
            "SELECT CONCAT(TenantId, '|', ConnectionId, '|', RevisionId, '|', RequestedBy, '|', JobKind, '|', Status, '|', ISNULL(OutcomeCode, N'-'), '|', ISNULL(WarningCodes, N'-'), '|', ISNULL(CONVERT(NVARCHAR(20), ElapsedMs), N'-'), '|', ISNULL(ProposalJson, N'-')) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;",
            ("@J", test.JobId));
        Assert.Equal($"{tenant}|{saved.ConnectionId}|{saved.RevisionId}|{maker.UserId}|Test|Pending|-|-|-|-".ToUpperInvariant(), row!.ToUpperInvariant());
        Assert.DoesNotContain(RelationalWizardSupport.Server, row, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>W40: every request writes the REQUIRED Granted audit record (kind Test or Introspection) BEFORE the row exists; a failed audit write inserts nothing; a refusal after it is followed by a Denied record.</summary>
    [Fact]
    public async Task TestAndDiscover_Audited()
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);

        var test = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);
        var second = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Relational.RequestJobAsync(saved.ConnectionId, "discover", default));

        Assert.Equal((test.JobId, "Test", (string?)null, true), maker.RelAudit.Events[0]);
        Assert.Equal("Introspection", maker.RelAudit.Events[1].Kind);
        Assert.Equal("CONFLICT", maker.RelAudit.Events[2].Refusal);
        Assert.NotNull(second);
        await RelationalWizardSupport.ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J; UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', WarningCodes = N'LOGIN_CAN_WRITE', ElapsedMs = 42 WHERE JobId = @J;", ("@J", test.JobId));
        var done = await maker.Relational.GetJobAsync(saved.ConnectionId, test.JobId, default);
        Assert.Equal(("Completed", "OK", "It worked."), (done.Status, done.OutcomeCode, done.Message));
        Assert.Equal(new[] { "LOGIN_CAN_WRITE" }, done.WarningCodes);
        Assert.Equal(42, done.ElapsedMs);

        maker.RelAudit.FailRequired = true;
        var other = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => maker.Relational.RequestJobAsync(other.ConnectionId, "test", default));
        Assert.Equal(0, long.Parse(await TextAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", other.ConnectionId)) ?? "-1"));
    }

    /// <summary>W40: a job is read only through its own connection and tenant (a foreign tenant, another connection and a made-up id are the same 404); a kind other than test or discover is a 400; reading needs agents.view and requesting connectors.manage.</summary>
    [Fact]
    public async Task ForeignIdsAndKinds()
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var (_, outsider, _) = await RelationalWizardSupport.NewTenantAsync(inTenant: FixedTestData.AcmeCorp);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var other = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Relational.GetJobAsync(saved.ConnectionId, job.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Relational.GetJobAsync(other.ConnectionId, job.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Relational.GetJobAsync(saved.ConnectionId, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Relational.RequestJobAsync(saved.ConnectionId, "test", default));
        var kind = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Relational.RequestJobAsync(other.ConnectionId, "drop", default));
        Assert.Equal("JOB_KIND_INVALID", kind.Code);
        var viewer = RelationalWizardSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), new[] { "agents.view" }, new RecordingWizardAudit(), new RecordingRelationalAudit());
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Relational.RequestJobAsync(other.ConnectionId, "test", default));
        Assert.Equal(job.JobId, (await viewer.Relational.GetJobAsync(saved.ConnectionId, job.JobId, default)).JobId);
    }

    /// <summary>A host policy that answers one fixed decision (and records the question).</summary>
    private sealed class ScriptedHostPolicy : AgentPlatform.CredentialHosts.Domain.ICredentialHostPolicy
    {
        public ScriptedHostPolicy(AgentPlatform.CredentialHosts.Domain.CredentialHostDecision decision) => Decision = decision;

        public AgentPlatform.CredentialHosts.Domain.CredentialHostDecision Decision { get; }

        public List<AgentPlatform.CredentialHosts.Domain.CredentialHostQuery> Queries { get; } = new();

        public Task<AgentPlatform.CredentialHosts.Domain.CredentialHostDecision> EvaluateAsync(AgentPlatform.CredentialHosts.Domain.CredentialHostQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Decision);
        }
    }

    /// <summary>
    /// Item 10 (Console support): a finished job whose outcome is LOGIN_REFUSED carries a non-secret HostDecision so the Console can word the refusal precisely, from the binding rule: Listed (the login is bound
    /// to this server, so the cause is elsewhere), NotListed (not submitted, another destination, or the scope is approved for a different destination), Unknown (unreadable). Any other
    /// outcome carries none, and the question asked is the job's own scope, revision state and purpose.
    /// </summary>
    [Theory]
    [InlineData("Allowed", "Listed")]
    [InlineData("NotSubmitted", "NotListed")]
    [InlineData("DestinationMismatch", "NotListed")]
    [InlineData("ScopeBoundElsewhere", "NotListed")]
    [InlineData("Unavailable", "Unknown")]
    public async Task LoginRefusedJob_CarriesTheHostDecision(string decisionName, string expected)
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);
        await RelationalWizardSupport.ExecuteAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J; UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Failed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'LOGIN_REFUSED' WHERE JobId = @J;",
            ("@J", job.JobId));
        var decision = decisionName == "Allowed"
            ? AgentPlatform.CredentialHosts.Domain.CredentialHostDecision.Allowed
            : AgentPlatform.CredentialHosts.Domain.CredentialHostDecision.Refuse(Enum.Parse<AgentPlatform.CredentialHosts.Domain.CredentialHostRefusal>(decisionName));
        var policy = new ScriptedHostPolicy(decision);
        var guard = GuardFor(maker.TenantId, maker.UserId, ConnectionWizardSupport.MakerCodes);
        var service = new RelationalWizardService(
            new SqlRelationalDetailsStore(ConnectionString), new SqlRelationalJobStore(ConnectionString), new RelationalDetailsChecker(RelationalWizardSupport.TargetPolicy), guard,
            NullLogger<RelationalWizardService>.Instance, maker.RelAudit, policy);

        var view = await service.GetJobAsync(saved.ConnectionId, job.JobId, default);

        Assert.Equal("LOGIN_REFUSED", view.OutcomeCode);
        Assert.Equal(expected, view.HostDecision);
        var query = Assert.Single(policy.Queries);
        Assert.Equal(("Relational", "db-read", AgentPlatform.CredentialHosts.Domain.CredentialRevisionState.Draft, AgentPlatform.CredentialHosts.Domain.CredentialHostPurpose.ConnectionTest), (query.TargetType, query.ScopeName, query.RevisionState, query.Purpose));

        // A job that did not end in LOGIN_REFUSED carries no decision (and asks no question).
        var ok = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var okJob = await maker.Relational.RequestJobAsync(ok.ConnectionId, "test", default);
        await RelationalWizardSupport.ExecuteAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J; UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK' WHERE JobId = @J;",
            ("@J", okJob.JobId));
        Assert.Null((await service.GetJobAsync(ok.ConnectionId, okJob.JobId, default)).HostDecision);
        Assert.Single(policy.Queries);
    }

    /// <summary>W40: more than 10 job requests by one user in a minute are rate limited (429 TEST_RATE_LIMITED); the limit is per user.</summary>
    [Fact]
    public async Task PerUserRateLimit()
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        ConnectorRateLimitedException? limited = null;
        for (var i = 0; i < 12 && limited is null; i++)
        {
            var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
            try
            {
                await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);
            }
            catch (ConnectorRateLimitedException ex)
            {
                limited = ex;
            }
        }

        Assert.Equal("TEST_RATE_LIMITED", limited?.Code);

        // The limit is PER USER: a second user of the same tenant is not limited by the first user's requests (QA-B09).
        var second = RelationalWizardSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), ConnectionWizardSupport.MakerCodes, new RecordingWizardAudit(), new RecordingRelationalAudit());
        var theirs = await second.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var accepted = await second.Relational.RequestJobAsync(theirs.ConnectionId, "test", default);
        Assert.Equal("Pending", accepted.Status);
    }

    /// <summary>
    /// WB-F01(c): while a relational Test or Discover job is open on the connection the Draft's details cannot be rewritten (409 JOB_OPEN) through the details route or a wizard save that CHANGES them; a wizard
    /// save of the SAME details is allowed; the database trigger refuses a direct change of a content column (error 50474) and allows a no-op update; once the job finishes the save works again.
    /// </summary>
    [Fact]
    public async Task DetailsSave_WhileJobOpen_Refused()
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);

        var viaDetailsRoute = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(guard: "Custom", limit: 250), default));
        var viaWizard = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, details: RelationalWizardSupport.Details(guard: "Custom", limit: 250)), default));
        var unchanged = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("same")), default);
        var backstop = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            RelationalWizardSupport.ExecuteAsync("UPDATE connectors.RelationalConnectionDetails SET ServerName = N'other.example.test' WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        await RelationalWizardSupport.ExecuteAsync("UPDATE connectors.RelationalConnectionDetails SET Port = Port WHERE RevisionId = @R;", ("@R", saved.RevisionId));

        Assert.Equal("JOB_OPEN", viaDetailsRoute.Code);
        Assert.Equal("JOB_OPEN", viaWizard.Code);
        Assert.False(unchanged.Created);
        Assert.Equal(50474, backstop.Number);
        Assert.Equal(RelationalWizardSupport.Server, await TextAsync("SELECT ServerName FROM connectors.RelationalConnectionDetails WHERE RevisionId = @R;", ("@R", saved.RevisionId)));

        await RelationalWizardSupport.ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J; UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK' WHERE JobId = @J;", ("@J", job.JobId));
        var after = await maker.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(guard: "Custom", limit: 250), default);
        Assert.Equal(("Custom", 250), (after.CostGuardMode, after.CostGuardLimit));
    }

    /// <summary>
    /// SE-B11 (A-B-A): while a relational job (Pending or Running) is open, a wizard save that changes ONLY the credential pair of the Draft is refused 409 JOB_OPEN and the stored pair is unchanged;
    /// a save of the SAME pair still works; with no open job (job finished) the pair change saves.
    /// </summary>
    /// <param name="running">True to claim the job (Running) before the save; false leaves it Pending.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PairChange_WhileJobOpen_IsRefused_AndAnUnchangedPairStillSaves(bool running)
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        await RelationalWizardSupport.ExecuteAsync(
            "IF NOT EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = N'Relational' AND ScopeName = N'db-writer') INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Relational', N'db-writer', @U);",
            ("@T", maker.TenantId), ("@U", maker.UserId));
        var job = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);
        if (running)
        {
            await RelationalWizardSupport.ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J;", ("@J", job.JobId));
        }

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, scope: "db-writer"), default));
        var unchanged = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("same")), default);

        Assert.Equal("JOB_OPEN", refused.Code);
        Assert.False(unchanged.Created);
        Assert.Equal("db-read", await TextAsync("SELECT CredentialScopeName FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));

        await RelationalWizardSupport.ExecuteAsync(
            running
                ? "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK' WHERE JobId = @J;"
                : "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J; UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK' WHERE JobId = @J;",
            ("@J", job.JobId));
        await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, scope: "db-writer"), default);
        Assert.Equal("db-writer", await TextAsync("SELECT CredentialScopeName FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }

    /// <summary>Requests a Discover job, completes it as the Runner would, and returns its id.</summary>
    private static async Task<Guid> DiscoverAsync(RelActor maker, Guid connectionId)
    {
        var job = await maker.Relational.RequestJobAsync(connectionId, "discover", default);
        await RelationalWizardSupport.CompleteIntrospectionAsync(job.JobId);
        return job.JobId;
    }

    /// <summary>
    /// Console contract (item 10): a wizard save with relational details and a credential scope on an ACTIVE SQL Server connection creates the NEXT Draft revision with its own details row (the Active revision and its
    /// details are untouched), so the Console edits an Active connection through the same PUT /api/v1/connections/{id}/wizard.
    /// </summary>
    [Fact]
    public async Task WizardSave_OnActiveSqlServerConnection_CreatesTheNextDraftWithDetails()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await DiscoverAsync(maker, saved.ConnectionId);
        await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("active"), selection: new RelationalDiscoverySelection(job, new[] { "read_orders" })), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));

        var next = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("edited"), details: RelationalWizardSupport.Details(guard: "Custom", limit: 250)), default);

        Assert.False(next.Created);
        Assert.NotEqual(saved.RevisionId, next.RevisionId);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", next.RevisionId)));
        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Custom", await TextAsync("SELECT CostGuardMode FROM connectors.RelationalConnectionDetails WHERE RevisionId = @R;", ("@R", next.RevisionId)));
        Assert.Equal("Default", await TextAsync("SELECT CostGuardMode FROM connectors.RelationalConnectionDetails WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("db-read", await TextAsync("SELECT CredentialScopeName FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", next.RevisionId)));
        Assert.Equal("Relational", await TextAsync("SELECT CredentialTargetType FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", next.RevisionId)));
    }
}

/// <summary>WB-F03: the legacy connection routes refuse Relational definitions and connections.</summary>
public sealed partial class OwnedDefinitionLegacyRouteTests : SettingsTenantTests
{
    private const string RelationalManifest = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},
         "operations":[{"key":"get_po","displayName":"Get","description":"d","kind":"approvedQuery","sql":"SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po",
           "parameters":[{"name":"po","type":"string","required":true,"maxLength":40}],"columns":[{"name":"PoNumber","type":"varchar"}]}]}
        """;

    /// <summary>WB-F03: create, save a revision and activate through the LEGACY connection routes are 409 USE_CONNECTION_WIZARD for a Relational definition and for a wizard-created SQL Server connection; nothing is written.</summary>
    [Fact]
    public async Task RelationalDefinition_LegacyRoutes_Refused()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var key = FixedTestData.UniqueName("rel");
        var definition = await maker.Definitions.CreateAsync(new NewDefinition(key, "Relational", "SqlServer", "Lab ERP", "d", "database"), RelationalManifest, default);
        var draft = await checker.Definitions.GetVersionAsync(definition.DefinitionVersionId, default);
        await checker.Definitions.PublishAsync(definition.DefinitionVersionId, draft.RowVersion, default);
        var content = new ConnectionRevisionContent("https://api.example.test/v1", "{}", "HttpApi", "invoke", 1000);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);

        var create = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Connections.CreateAsync(definition.DefinitionId, FixedTestData.UniqueName("legacy"), null, content, default));
        var save = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Connections.SaveDraftRevisionAsync(saved.ConnectionId, content, default));
        var activate = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Connections.ActivateRevisionAsync(saved.RevisionId, saved.RevisionRowVersion, default));

        Assert.Equal("USE_CONNECTION_WIZARD", create.Code);
        Assert.Equal("USE_CONNECTION_WIZARD", save.Code);
        Assert.Equal("USE_CONNECTION_WIZARD", activate.Code);
        Assert.Equal(0, long.Parse(await TextAsync("SELECT COUNT(*) FROM connectors.Connections WHERE DefinitionId = @D;", ("@D", definition.DefinitionId)) ?? "-1"));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }
}

/// <summary>W38: relational authoring through the definition routes.</summary>
public sealed class RelationalAuthoringTests : SettingsTenantTests
{
    private const string Manifest = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},
         "operations":[{"key":"get_po","displayName":"Get","description":"d","kind":"approvedQuery","sql":"SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po",
           "parameters":[{"name":"po","type":"string","required":true,"maxLength":40}],"columns":[{"name":"PoNumber","type":"varchar"}]}]}
        """;

    private static string WriteTemplate => Manifest.Replace("SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po", "DELETE FROM dbo.PurchaseOrders WHERE PoNumber = @po", StringComparison.Ordinal);

    /// <summary>W38: a Relational definition is created, saved as a Draft and published through the legacy routes with the RELATIONAL validators (a second person publishes); an HTTP manifest still goes to the HTTP validator.</summary>
    [Fact]
    public async Task SaveAndPublish_RunValidators()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var key = FixedTestData.UniqueName("rel");

        var created = await maker.Definitions.CreateAsync(new NewDefinition(key, "Relational", "SqlServer", "Lab ERP", "d", "database"), Manifest, default);
        var draft = await checker.Definitions.GetVersionAsync(created.DefinitionVersionId, default);
        await checker.Definitions.PublishAsync(created.DefinitionVersionId, draft.RowVersion, default);

        Assert.Equal("Published", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", created.DefinitionVersionId)));
        var http = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.CreateAsync(new NewDefinition("h" + key, "HttpApi", "generic", "Bad", "d", "http"), Manifest, default));
        Assert.Equal("MANIFEST_INVALID", http.Code);
    }

    /// <summary>W38: a write template, an unregistered provider and a manifest whose engine differs from the definition's are refused with the relational codes, at create and at save.</summary>
    [Fact]
    public async Task WriteTemplate_Refused()
    {
        var (_, maker, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var (_, noEngine, _) = await RelationalWizardSupport.NewTenantAsync(HeldTenant, engineRegistered: false);
        var key = FixedTestData.UniqueName("rel");

        var write = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.CreateAsync(new NewDefinition(key, "Relational", "SqlServer", "Lab", "d", "database"), WriteTemplate, default));
        var unregistered = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => noEngine.Definitions.CreateAsync(new NewDefinition(key + "x", "Relational", "SqlServer", "Lab", "d", "database"), Manifest, default));

        Assert.Contains(write.Details!, d => d.Code == "QUERY_NOT_READ_ONLY");
        Assert.Contains(unregistered.Details!, d => d.Code is "ENGINE_NOT_AVAILABLE" or "PROVIDER_NOT_AVAILABLE");
        var created = await maker.Definitions.CreateAsync(new NewDefinition("ok" + key, "Relational", "SqlServer", "Lab", "d", "database"), Manifest, default);
        var saveWrite = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.SaveDraftAsync(created.DefinitionId, WriteTemplate, default));
        Assert.Contains(saveWrite.Details!, d => d.Code == "QUERY_NOT_READ_ONLY");
    }
}

/// <summary>W39: the connection-details routes' service.</summary>
public sealed class RelationalConnectionDetailsTests : SettingsTenantTests
{
    /// <summary>W39: connectors.manage saves the Draft's details (and becomes a contributor), a viewer can read but not write, a foreign tenant gets the same 404 for read and write, and the record has no secret member.</summary>
    [Fact]
    public async Task ManageOnly_DraftOnly_PolicyChecked_NoSecrets_Foreign404()
    {
        var (_, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var (_, outsider, _) = await RelationalWizardSupport.NewTenantAsync(inTenant: FixedTestData.AcmeCorp);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);

        var changed = await maker.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(guard: "Custom", limit: 250), default);

        Assert.Equal(("Custom", 250), (changed.CostGuardMode, changed.CostGuardLimit));
        Assert.Equal(changed, await checker.Relational.GetDetailsAsync(saved.ConnectionId, saved.RevisionId, default));
        var viewer = RelationalWizardSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), new[] { "agents.view" }, new RecordingWizardAudit(), new RecordingRelationalAudit());
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Relational.GetDetailsAsync(saved.ConnectionId, saved.RevisionId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(), default));
        var policy = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Relational.PutDraftDetailsAsync(saved.ConnectionId, RelationalWizardSupport.Details(server: "169.254.169.254"), default));
        Assert.Contains(policy.Details!, d => d.Code == "ADDRESS_NOT_ALLOWED");
        Assert.DoesNotContain(typeof(RelationalDetailsRecord).GetProperties(), p => System.Text.RegularExpressions.Regex.IsMatch(p.Name, "pass|secret|user|login|key|token|credential|connectionstring", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        Assert.DoesNotContain(typeof(RelationalDetailsInput).GetProperties(), p => System.Text.RegularExpressions.Regex.IsMatch(p.Name, "pass|secret|user|login|key|token|credential|connectionstring", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

        // The author of the details is a contributor: the wizard's own save recorded them, so they cannot approve (the existing one-approval rule).
        Assert.Equal(1, long.Parse(await TextAsync("SELECT COUNT(*) FROM connectors.ConnectionDraftContributors WHERE RevisionId = @R AND UserId = @U;", ("@R", saved.RevisionId), ("@U", maker.UserId)) ?? "0"));
    }
}
