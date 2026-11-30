// File: LinkLoginWriteRightsGateTests.cs
// The Runner's run-time write-rights gate for project link logins (build-project-connections-b, slice L2; owner revision 2026-11-27, defence in depth), with the REAL gate reader
// (SqlProjectConnectionLinkGate) over real rows on the test database named by AGENTPLATFORM_TEST_DATABASE (migration 0074 applied) and the real DefinitionToolRuntime in front of a counting
// relational runtime (so "no login requested, nothing sent" is "the engine runtime was never reached"):
//   * the newest Completed LinkLoginCheck of THIS link (any revision of it) for exactly (the approved revision's pair, the connection's Active destination) says can-write: the step is refused
//     WRITABLE_LOGIN_NOT_ALLOWED with the plain message, flagged LinkRefused (Validation, never retried), and the engine runtime is never reached;
//   * a read-only result, an unknown result, NO evidence at all (a carried-over link), a failed check, and evidence for ANOTHER pair or destination (hash mismatch) all run exactly as before;
//   * the newest matching check wins (a DBA fix, then a re-check, lets the project run again; a later can-write check refuses again).
// Needs the SQL Server test database.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

/// <summary>The write-rights gate of a project link's login on the Runner.</summary>
public sealed class LinkLoginWriteRightsGateTests
{
    private const string Server = "db1.example.test";
    private const int Port = 1433;
    private const string Database = "Lab";
    private const string LinkScope = "link-login";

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

    /// <summary>One scenario: a Relational connection with an Active revision, a NULL-project link whose approved revision names the link pair, and a run outside a project.</summary>
    private sealed class Scenario
    {
        public World World { get; init; } = null!;

        public Guid ConnectionId { get; init; }

        public Guid ActiveRevisionId { get; init; }

        public Guid LinkId { get; init; }

        public Guid LinkRevisionId { get; init; }

        public Guid RunId { get; init; }

        public CountingRelational Relational { get; init; } = null!;

        public SqlProjectConnectionLinkGate Gate { get; init; } = null!;

        public DefinitionToolRuntime Runtime { get; init; } = null!;

        public Task<ProjectLinkGateDecision> CheckAsync() => Gate.CheckAsync(World.TenantId, RunId, ConnectionId, "list_invoices", default);

        public async Task<DefinitionToolOutcome> RunAsync() =>
            await Runtime.RunAsync(new DefinitionToolCall(World.TenantId, RunId, "node1", Tool(ConnectionId), "{}"), default);
    }

    private static ToolVersionDefinition Tool(Guid connectionId) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, "pinned_tool", "d", 1, AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Published,
        "Relational", "query", "{\"type\":\"object\"}", AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.Write,
        null, null, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        ConnectorOperationKey: "query", OperationStatus: "Available", ConnectorHasAvailableOperation: true,
        ConnectorDefinitionVersionId: Guid.NewGuid(), ConnectionId: connectionId, DefinitionOperationKey: "list_invoices");

    /// <summary>Test helper: builds the scenario. The link's approved revision names the pair Relational/link-login.</summary>
    private static async Task<Scenario> CreateAsync()
    {
        var world = await CreateWorldAsync();
        var definition = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Relational', N'SqlServer', N'Rel', N'database', @U);",
            ("@D", definition), ("@T", world.TenantId), ("@K", FixedTestData.UniqueName("r")), ("@U", world.Author.UserId));
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connection), ("@T", world.TenantId), ("@D", definition), ("@N", FixedTestData.UniqueName("rel")), ("@U", world.Author.UserId));
        await ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'relational:details', N'Relational', N'db-read', 1000, @A);",
            ("@R", revision), ("@C", connection), ("@T", world.TenantId), ("@A", world.Author.UserId));
        await ExecAsync("INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, @S, @P, @D, N'Mandatory');",
            ("@T", world.TenantId), ("@C", connection), ("@R", revision), ("@S", Server), ("@P", Port), ("@D", Database));
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", world.Approver.UserId), ("@R", revision));
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revision), ("@C", connection));

        var (link, linkRevision) = await SeedLinkAsync(world, connection, null, "Relational", LinkScope);
        var (_, run) = await SeedUngroupedRunAsync(world);
        var runtimeCounting = new CountingRelational();
        var gate = new SqlProjectConnectionLinkGate(SqlTestSupport.ConnectionString, new SqlRunAttributionReader(SqlTestSupport.ConnectionString, TimeProvider.System), NullLogger<SqlProjectConnectionLinkGate>.Instance);
        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, gate, NullLogger<DefinitionToolRuntime>.Instance, relational: runtimeCounting);
        return new Scenario { World = world, ConnectionId = connection, ActiveRevisionId = revision, LinkId = link, LinkRevisionId = linkRevision, RunId = run, Gate = gate, Runtime = runtime, Relational = runtimeCounting };
    }

    /// <summary>Seeds a run of a workflow outside any project.</summary>
    private static async Task<(Guid WorkflowId, Guid RunId)> SeedUngroupedRunAsync(World world)
    {
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        var run = Guid.NewGuid();
        world.Held.AddWorkflow(workflow);
        world.Held.AddRun(run);
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'write-rights gate', @U, SYSUTCDATETIME(), NULL);",
            ("@W", workflow), ("@T", world.TenantId), ("@N", FixedTestData.UniqueName("wr")), ("@U", SqlTestSupport.DevUserId));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt) VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@V", version), ("@W", workflow), ("@U", SqlTestSupport.DevUserId));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId) VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME(), @S);",
            ("@R", run), ("@T", world.TenantId), ("@V", version), ("@D", "wr-" + run.ToString("N")), ("@S", world.Author.UserId));
        return (workflow, run);
    }

    /// <summary>Inserts a finished LinkLoginCheck job for a link revision (as the Platform API inserts it and the Runner completes it).</summary>
    /// <param name="s">The scenario.</param>
    /// <param name="linkRevisionId">The link revision the job checked.</param>
    /// <param name="status">Completed or Failed.</param>
    /// <param name="outcome">The outcome code.</param>
    /// <param name="warnings">The stored warning list, or null.</param>
    /// <param name="hash">The stored evidence hash, or null.</param>
    /// <param name="completedAtOffsetSeconds">Seconds after now to stamp CompletedAt (ordering: a larger value is newer).</param>
    private static async Task SeedCheckAsync(Scenario s, Guid linkRevisionId, string status, string outcome, string? warnings, string? hash, int completedAtOffsetSeconds)
    {
        var job = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId) VALUES (@J, @T, @C, @R, @U, N'LinkLoginCheck', @L);",
            ("@J", job), ("@T", s.World.TenantId), ("@C", s.ConnectionId), ("@R", s.ActiveRevisionId), ("@U", s.World.Author.UserId), ("@L", linkRevisionId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'gate-test' WHERE JobId = @J;", ("@J", job));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = @S, CompletedAt = DATEADD(SECOND, @O, SYSUTCDATETIME()), OutcomeCode = @Code, WarningCodes = @W, TestedTargetSha256 = @H WHERE JobId = @J;",
            ("@S", status), ("@O", completedAtOffsetSeconds), ("@Code", outcome), ("@W", warnings), ("@H", hash), ("@J", job));
    }

    private static string ExpectedHash(string scope = LinkScope, string server = Server, int port = Port) => WriteRightsTarget.Hash("Relational", scope, server, port, Database);

    private const string WritableMessage = "This project's login can change data. Ask your DBA for a read-only login, then check the login again.";

    /// <summary>A can-write check of exactly this pair and destination refuses the step with the plain message: LinkRefused (Validation, never retried), and the relational runtime is never reached (no login, nothing sent).</summary>
    [Fact]
    public async Task CanWriteEvidence_RefusesTheStep_AndNothingReachesTheEngine()
    {
        var s = await CreateAsync();
        await SeedCheckAsync(s, s.LinkRevisionId, "Completed", "OK", "LOGIN_CAN_WRITE,LOGIN_CAN_ALTER", ExpectedHash(), 0);

        var decision = await s.CheckAsync();
        var outcome = await s.RunAsync();

        Assert.Equal(ProjectLinkGateResult.WritableLogin, decision.Result);
        Assert.True(outcome.Refused);
        Assert.True(outcome.LinkRefused);
        Assert.False(outcome.Retryable);
        Assert.False(outcome.PlatformFault);
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", outcome.ErrorCode);
        Assert.Equal(WritableMessage, outcome.ErrorMessage);
        Assert.Equal(0, s.Relational.Calls);
        Assert.True(DefinitionToolRuntime.IsLinkRefusalCode(outcome.ErrorCode));
    }

    /// <summary>A read-only result, an unknown result and a failed check all let the step run; a sysadmin result from a FAILED job is ignored.</summary>
    [Theory]
    [InlineData("Completed", "OK", null)]
    [InlineData("Completed", "OK", "LOGIN_CAN_REACH_OTHER_DATABASES")]
    [InlineData("Completed", "OK", "LOGIN_RIGHTS_UNKNOWN")]
    [InlineData("Failed", "DB_LOGIN_FAILED", "LOGIN_IS_SYSADMIN")]
    public async Task NonWritableEvidence_RunsAsBefore(string status, string outcome, string? warnings)
    {
        var s = await CreateAsync();
        await SeedCheckAsync(s, s.LinkRevisionId, status, outcome, warnings, ExpectedHash(), 0);

        var result = await s.RunAsync();

        Assert.True(result.IsOk, result.ErrorCode + " " + result.ErrorMessage);
        Assert.Equal(1, s.Relational.Calls);
    }

    /// <summary>No evidence at all (a carried-over link, or a link never checked) keeps running exactly as today.</summary>
    [Fact]
    public async Task NoEvidence_RunsAsBefore()
    {
        var s = await CreateAsync();

        var decision = await s.CheckAsync();
        var result = await s.RunAsync();

        Assert.Equal(ProjectLinkGateResult.Allowed, decision.Result);
        Assert.True(result.IsOk, result.ErrorCode + " " + result.ErrorMessage);
    }

    /// <summary>Evidence for ANOTHER pair, another server or another port (a hash that is not the expected one) is ignored: the step runs.</summary>
    [Theory]
    [InlineData("other-login", Server, Port)]
    [InlineData(LinkScope, "other.example.test", Port)]
    [InlineData(LinkScope, Server, 1434)]
    public async Task EvidenceForAnotherTarget_IsIgnored(string scope, string server, int port)
    {
        var s = await CreateAsync();
        await SeedCheckAsync(s, s.LinkRevisionId, "Completed", "OK", "LOGIN_IS_SYSADMIN", ExpectedHash(scope, server, port), 0);

        var decision = await s.CheckAsync();

        Assert.Equal(ProjectLinkGateResult.Allowed, decision.Result);
    }

    /// <summary>Evidence of a check with no stored hash (the Runner could not pin the target) is never used, even when it says can-write.</summary>
    [Fact]
    public async Task EvidenceWithNoHash_IsIgnored()
    {
        var s = await CreateAsync();
        await SeedCheckAsync(s, s.LinkRevisionId, "Completed", "OK", "LOGIN_CAN_WRITE", null, 0);

        Assert.Equal(ProjectLinkGateResult.Allowed, (await s.CheckAsync()).Result);
    }

    /// <summary>The NEWEST matching check wins: can-write then a later read-only re-check runs; a later can-write check refuses again.</summary>
    [Fact]
    public async Task TheNewestMatchingCheck_Wins()
    {
        var s = await CreateAsync();
        await SeedCheckAsync(s, s.LinkRevisionId, "Completed", "OK", "LOGIN_CAN_WRITE", ExpectedHash(), -60);
        Assert.Equal(ProjectLinkGateResult.WritableLogin, (await s.CheckAsync()).Result);

        await SeedCheckAsync(s, s.LinkRevisionId, "Completed", "OK", null, ExpectedHash(), -30);
        Assert.Equal(ProjectLinkGateResult.Allowed, (await s.CheckAsync()).Result);

        await SeedCheckAsync(s, s.LinkRevisionId, "Completed", "OK", "LOGIN_CAN_EXECUTE", ExpectedHash(), -10);
        Assert.Equal(ProjectLinkGateResult.WritableLogin, (await s.CheckAsync()).Result);
    }

    /// <summary>A check of ANY revision of the same link counts: a can-write check of a Pending second revision that names the same pair refuses the approved first revision, and a check of another link's revision does not.</summary>
    [Fact]
    public async Task AnyRevisionOfTheSameLink_Counts_AnotherLinkDoesNot()
    {
        var s = await CreateAsync();
        var assetId = Guid.NewGuid();
        var loginName = FixedTestData.UniqueName("login");
        s.World.Held.AddAssets(s.World.TenantId, loginName);
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, NULL, @N, 5, N'Relational', @S);",
            ("@A", assetId), ("@T", s.World.TenantId), ("@N", loginName), ("@S", LinkScope));
        var secondRevision = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 2, N'ChangeLogin', N'Pending', @A, N'Relational', @S, N'All', @U);",
            ("@R", secondRevision), ("@L", s.LinkId), ("@T", s.World.TenantId), ("@A", assetId), ("@S", LinkScope), ("@U", s.World.Author.UserId));

        // Another link (a project link) to the same connection, checked can-write with the same pair: it is not THIS link.
        var (projectId, _) = await SeedRunAsync(s.World, null);
        var (_, otherLinkRevision) = await SeedLinkAsync(s.World, s.ConnectionId, projectId, "Relational", LinkScope);
        await SeedCheckAsync(s, otherLinkRevision, "Completed", "OK", "LOGIN_CAN_WRITE", ExpectedHash(), -20);
        Assert.Equal(ProjectLinkGateResult.Allowed, (await s.CheckAsync()).Result);

        await SeedCheckAsync(s, secondRevision, "Completed", "OK", "LOGIN_CAN_WRITE", ExpectedHash(), -10);
        Assert.Equal(ProjectLinkGateResult.WritableLogin, (await s.CheckAsync()).Result);
    }
}
