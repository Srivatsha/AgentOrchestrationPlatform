// File: ProjectConnectionLinkServiceTests.cs
// [DB] build-project-connections A3 against the REAL ProjectConnectionLinkService over the REAL SqlProjectConnectionLinkStore on the test database named by AGENTPLATFORM_TEST_DATABASE
// (migrations 0069 and 0070 applied). Project reach, the audit seam and the login store are fakes (the HTTP, audit-row and permission-policy proofs are in the Gateway test project's
// ProjectConnectionLinksHttpTests); everything else, including the maker-checker triggers, the unique indexes and the approval transaction, is real SQL. Proven here:
//   * the link lifecycle (request, approve, change login, change data, change both, reject, withdraw, remove) with the exact audit facts and the REQUIRED write before every change;
//   * maker-checker in code AND in SQL (the store maps the decision CHECK to MAKER_CHECKER), only project admins request (tenant Admins for "outside a project"), the 404 rule for a
//     missing or foreign connection, project, asset and link, one live link and one open change (also under concurrency), the kind rule (Microsoft 365 never takes a password login),
//     Selected-operation validation and "a later operation is not granted";
//   * SE-P01 provenance at request, at approval (a forged pending row is LINK_CHANGED) and in the choices; case (a) takes precedence;
//   * SE-P10 approval re-checks (connection archived, asset pair or kind changed, operation no longer offered, link removed, stale pointer) and races (two approvals, approve against remove);
//   * SE-P08 visibility on the connection side; the approval view (origin, also reaches by pair, previous login, own request); the pending queue; the choices; the usage counts; linkable connections;
//     rejecting or withdrawing the first revision removes the link; the rate limit.

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Service and store tests of project connection links over real SQL.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class ProjectConnectionLinkServiceTests : SettingsTenantTests
{
    /// <summary>The foreign-target test needs a second tenant with durable rows of its own, so the class holds Test Isolation too.</summary>
    protected override bool WithOther => true;

    private const string Publish = "connectors.publish";
    private const string Manage = "connectors.manage";
    private const string TwoOperations = "{\"operations\":[{\"key\":\"op_a\",\"displayName\":\"Read invoices\",\"http\":{\"method\":\"GET\",\"path\":\"/a\"}},{\"key\":\"op_b\",\"displayName\":\"Read vendors\",\"http\":{\"method\":\"GET\",\"path\":\"/b\"}}]}";

    internal sealed class FakeAccess : IProjectLinkProjectAccess
    {
        private readonly HashSet<(Guid User, Guid Project)> _members = new();
        private readonly HashSet<(Guid User, Guid Project)> _owners = new();
        private readonly HashSet<Guid> _admins = new();

        public void Member(Guid user, Guid project) => _members.Add((user, project));

        public void Owner(Guid user, Guid project)
        {
            _members.Add((user, project));
            _owners.Add((user, project));
        }

        public void TenantAdmin(Guid user) => _admins.Add(user);

        public Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult(_admins.Contains(userId) || _members.Contains((userId, projectId)));

        public Task<bool> CanAdministerAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult(_admins.Contains(userId) || _owners.Contains((userId, projectId)));

        public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) => Task.FromResult(_admins.Contains(userId));
    }

    internal sealed class RecordingAudit : IProjectLinkAudit
    {
        private readonly object _gate = new();
        private ProjectLinkAuditFacts _facts = new();
        public readonly List<ProjectLinkAuditFacts> Required = new();
        public bool FailRequired;

        public void Describe(ProjectLinkAuditFacts facts)
        {
            lock (_gate)
            {
                Merge(facts);
            }
        }

        private void Merge(ProjectLinkAuditFacts facts) =>
            _facts = new ProjectLinkAuditFacts(
                facts.LinkId ?? _facts.LinkId, facts.RevisionId ?? _facts.RevisionId, facts.ConnectionId ?? _facts.ConnectionId, facts.ProjectId ?? _facts.ProjectId, facts.AssetId ?? _facts.AssetId,
                facts.TargetType ?? _facts.TargetType, facts.ScopeName ?? _facts.ScopeName, facts.DataScope ?? _facts.DataScope, facts.OperationCount ?? _facts.OperationCount, facts.ChangeKind ?? _facts.ChangeKind, facts.JobId ?? _facts.JobId);

        public Task RequireAsync(CancellationToken cancellationToken)
        {
            if (FailRequired)
            {
                throw new InvalidOperationException("audit store down");
            }

            lock (_gate)
            {
                Required.Add(_facts);
                _facts = new ProjectLinkAuditFacts();
            }

            return Task.CompletedTask;
        }
    }

    internal sealed class FakeLogins : IProjectLinkLoginStore
    {
        public bool CanStore { get; set; } = true;
    }

    internal sealed class Limit : IProjectLinkRateLimiter
    {
        public bool TryAcquire(Guid userId) => true;
    }

    internal sealed record Conn(Guid Id, Guid DefinitionId, string Scope, string Name);

    internal sealed class Rig
    {
        public LinkWorld W = null!;
        public readonly FakeAccess Access = new();
        public readonly RecordingAudit Audit = new();
        public readonly FakeLogins Logins = new();
        public IProjectLinkRateLimiter Limiter = new Limit();
        public readonly SqlProjectConnectionLinkStore Store = new(ConnectionString);
        public Guid Stranger;

        /// <summary>Builds the rig over a fixed tenant (Test Main by default; the held Test Settings tenant for the classes that hold it).</summary>
        /// <param name="inTenant">The fixed tenant, or null for Test Main.</param>
        /// <returns>The rig.</returns>
        public static async Task<Rig> NewAsync(Guid? inTenant = null)
        {
            var rig = new Rig { W = await NewWorldAsync(inTenant), Stranger = FixedTestData.Users.Outsider };
            rig.Access.Owner(rig.W.Maker, rig.W.ProjectA);
            rig.Access.Owner(rig.W.Maker, rig.W.ProjectB);
            return rig;
        }

        public ProjectConnectionLinkService As(Guid user, params string[] codes) =>
            new(Store, Access, Audit, Limiter, Logins, GuardFor(W.TenantId, user, codes), NullLogger<ProjectConnectionLinkService>.Instance);

        public ProjectConnectionLinkService Maker => As(W.Maker, Manage);

        public ProjectConnectionLinkService Checker => As(W.Checker, Publish);

        /// <summary>Creates an Active connection of an engine with a pair (and optional mailbox protocol).</summary>
        public async Task<Conn> ConnectionAsync(string engine = "HttpApi", string provider = "generic", string? target = "HttpApi", string manifest = TwoOperations, string? mailbox = null, string? pairScope = null)
        {
            var d = Guid.NewGuid();
            await ExecAsync(
                "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, @P, N'Test definition', N'globe', @U);",
                ("@D", d), ("@T", W.TenantId), ("@K", FixedTestData.UniqueName("d")), ("@E", engine), ("@P", provider), ("@U", W.Maker));
            var version = await NewVersionAsync(W.TenantId, d, W.Maker, 1, manifest);
            await PublishVersionAsync(version, W.Checker);
            var c = await NewConnectionAsync(W.TenantId, d, W.Maker);
            var scope = target is null ? null : pairScope ?? FixedTestData.UniqueName("s");
            var revision = Guid.NewGuid();
            await ExecAsync(
                "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @CT, @CS, @A);",
                ("@R", revision), ("@C", c), ("@T", W.TenantId), ("@CT", target), ("@CS", scope), ("@A", W.Maker));
            if (engine == "Relational")
            {
                await ExecAsync(
                    "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, N'sql-lab.example.test', 1433, N'Lab', N'Mandatory');",
                    ("@T", W.TenantId), ("@C", c), ("@R", revision));
            }

            if (mailbox == "graph")
            {
                await ExecAsync("INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, Port, MailboxAddress) VALUES (@T, @C, @R, N'graph', 443, N'ap@example.test');", ("@T", W.TenantId), ("@C", c), ("@R", revision));
            }
            else if (mailbox == "imap")
            {
                await ExecAsync("INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R, N'imap', N'mail.example.test', 993, N'implicitTls');", ("@T", W.TenantId), ("@C", c), ("@R", revision));
            }

            await ActivateRevisionAsync(revision, W.Checker);
            await SetActivePointerAsync(c);
            return new Conn(c, d, scope ?? string.Empty, await TextValueAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", c)));
        }

        /// <summary>Creates an Active SQL Server connection with a Relational pair.</summary>
        public Task<Conn> SqlAsync(string? pairScope = null) => ConnectionAsync("Relational", "SqlServer", "Relational", pairScope: pairScope);

        public Task<Guid> AssetAsync(string target, string scope, Guid? project = null, string? kind = null)
        {
            return CreateAsync();

            async Task<Guid> CreateAsync()
            {
                var id = await NewCredentialAssetAsync(W.TenantId, project, target, scope);
                if (kind is not null)
                {
                    await ExecAsync("UPDATE assets.Assets SET CredentialKind = @K WHERE AssetId = @A;", ("@K", kind), ("@A", id));
                }

                return id;
            }
        }

        /// <summary>Requests a link and approves it (maker requests, checker approves).</summary>
        public async Task<LinkRequestedView> ApprovedLinkAsync(Guid connection, Guid? project, Guid? asset, string dataScope = "all", params string[] operations)
        {
            var made = await Maker.RequestAsync(new CreateLinkCommand(connection, project, asset, dataScope, operations), CancellationToken.None);
            await LinkLoginEvidenceSupport.RecordReadOnlyIfRelationalAsync(W.TenantId, W.Maker, made.RevisionId); // slice L3: a SQL connection's link needs read-only evidence to be approved
            await Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);
            return made;
        }
    }

    /// <summary>The shared helper activates the revision row only; real activation also moves the connection's ActiveRevisionId, which the link rules read.</summary>
    private static Task SetActivePointerAsync(Guid connection) =>
        ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = (SELECT RevisionId FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Active') WHERE ConnectionId = @C;", ("@C", connection));

    private static async Task<ProjectConnectionLinkException> RefusedAsync(Task task) => await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => task);

    private static async Task<string?> TextAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync() is { } scalar && scalar is not DBNull ? Convert.ToString(scalar) : null;
    }

    private static Task<string?> StatusOfAsync(Guid revision) => TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", revision));

    private static Task<string?> PointerOfAsync(Guid link) => TextAsync("SELECT CONVERT(NVARCHAR(36), ApprovedRevisionId) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@L", link));

    private static async Task<long> CountAsync(string sql, params (string Name, object? Value)[] parameters) => Convert.ToInt64(await TextAsync(sql, parameters));

    private static (string Code, int Status) Of(ProjectConnectionLinkException ex) => (ex.Code, ex.Status);

    // ------------------------------------------------------------------ lifecycle

    /// <summary>The whole lifecycle with its audit facts: request, approve, change login, second change refused, withdraw, change data, reject, change both, approve (old Superseded), no-change refused, remove.</summary>
    [Fact]
    public async Task Lifecycle_Request_Approve_Change_Reject_Withdraw_Remove()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var login1 = await r.AssetAsync("HttpApi", conn.Scope);
        var login2 = await r.AssetAsync("HttpApi", "other" + conn.Scope);

        // Request: Pending, WaitingForApproval, the requester may withdraw but not change yet.
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, login1, "all", null), CancellationToken.None);
        Assert.Equal("WaitingForApproval", made.Status);
        var audit = Assert.Single(r.Audit.Required);
        Assert.Equal((made.LinkId, made.RevisionId, conn.Id, r.W.ProjectA, login1), (audit.LinkId, audit.RevisionId, audit.ConnectionId, audit.ProjectId, audit.AssetId));
        Assert.Equal(("HttpApi", conn.Scope, "All", 0, "Create"), (audit.TargetType, audit.ScopeName, audit.DataScope, audit.OperationCount, audit.ChangeKind));
        var row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal(("WaitingForApproval", made.RevisionId, true, false, true), (row.Status, row.PendingRevisionId, row.CanWithdraw, row.CanChange, row.CanRemove));
        Assert.Equal(conn.Id, row.Connection.Id);
        Assert.Equal("rest-api", row.Connection.TypeKey);
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));
        Assert.Null(await PointerOfAsync(made.LinkId));

        // Approve: Approved, the pointer moves, the decider is recorded.
        await r.Checker.ApproveAsync(made.RevisionId, "looks right", CancellationToken.None);
        Assert.Equal("Approved", await StatusOfAsync(made.RevisionId));
        Assert.Equal(made.RevisionId.ToString(), (await PointerOfAsync(made.LinkId))!, ignoreCase: true);
        Assert.Equal(r.W.Checker.ToString(), (await TextAsync("SELECT CONVERT(NVARCHAR(36), DecidedBy) FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", made.RevisionId)))!, ignoreCase: true);
        Assert.Equal(2, r.Audit.Required.Count);
        Assert.Equal((made.LinkId, made.RevisionId), (r.Audit.Required[1].LinkId, r.Audit.Required[1].RevisionId));
        row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal(("Approved", true), (row.Status, row.CanChange));

        // Change login: a new Pending revision, the approved one stays in force.
        var change = await r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(login2, "all", null), CancellationToken.None);
        Assert.Equal("ChangeLogin", r.Audit.Required[^1].ChangeKind);
        row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal(("ChangeWaitingForApproval", login1, change.RevisionId), (row.Status, row.Login!.AssetId, row.PendingRevisionId));
        Assert.Equal(made.RevisionId.ToString(), (await PointerOfAsync(made.LinkId))!, ignoreCase: true);
        var second = await RefusedAsync(r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(login2, "all", null), CancellationToken.None));
        Assert.Equal(("CHANGE_PENDING", 409), Of(second));

        // Withdraw it: back to Approved.
        await r.Maker.WithdrawAsync(change.RevisionId, CancellationToken.None);
        Assert.Equal("Withdrawn", await StatusOfAsync(change.RevisionId));
        Assert.Null((await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None)).Single().PendingRevisionId);

        // Change data only, then reject it with a comment.
        var data = await r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(login1, "selected", new[] { "op_a" }), CancellationToken.None);
        Assert.Equal(("ChangeData", "Selected", 1), (r.Audit.Required[^1].ChangeKind, r.Audit.Required[^1].DataScope, r.Audit.Required[^1].OperationCount));
        await r.Checker.RejectAsync(data.RevisionId, "not now", CancellationToken.None);
        Assert.Equal("Rejected", await StatusOfAsync(data.RevisionId));
        Assert.Equal("not now", await TextAsync("SELECT DecisionComment FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", data.RevisionId)));
        Assert.Equal(made.RevisionId.ToString(), (await PointerOfAsync(made.LinkId))!, ignoreCase: true);

        // Change both, approve: the old revision is Superseded, the pointer moves, operations are stored.
        var both = await r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(login2, "selected", new[] { "op_a", "op_b", "op_a" }), CancellationToken.None);
        Assert.Equal("ChangeLoginAndData", r.Audit.Required[^1].ChangeKind);
        Assert.Equal(2, r.Audit.Required[^1].OperationCount);
        await r.Checker.ApproveAsync(both.RevisionId, null, CancellationToken.None);
        Assert.Equal(("Superseded", "Approved"), (await StatusOfAsync(made.RevisionId), await StatusOfAsync(both.RevisionId)));
        Assert.Equal(both.RevisionId.ToString(), (await PointerOfAsync(made.LinkId))!, ignoreCase: true);
        row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal(("selected", 2, login2), (row.DataScope, row.OperationCount, row.Login!.AssetId));

        // Nothing different from what is approved: NO_CHANGE.
        var same = await RefusedAsync(r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(login2, "selected", new[] { "op_b", "op_a" }), CancellationToken.None));
        Assert.Equal(("NO_CHANGE", 400), Of(same));

        // Remove: no approval, the link is gone from the lists and can be requested again.
        await r.Maker.RemoveAsync(made.LinkId, CancellationToken.None);
        Assert.Empty(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L AND RemovedAt IS NOT NULL AND RemovedBy IS NOT NULL;", ("@L", made.LinkId)));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(login1, "all", null), CancellationToken.None))));
        var again = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, login1, "all", null), CancellationToken.None);
        Assert.NotEqual(made.LinkId, again.LinkId);
        Assert.True(r.Audit.Required.Count >= 9, "every mutating call writes its required audit record first");
    }

    /// <summary>Removing a link withdraws its Pending revision in the same transaction.</summary>
    [Fact]
    public async Task Remove_WithdrawsThePendingRevision()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset);
        var change = await r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(asset, "selected", new[] { "op_a" }), CancellationToken.None);

        await r.Maker.RemoveAsync(made.LinkId, CancellationToken.None);

        Assert.Equal("Withdrawn", await StatusOfAsync(change.RevisionId));
        var late = await RefusedAsync(r.Checker.ApproveAsync(change.RevisionId, null, CancellationToken.None));
        Assert.Equal(("ALREADY_DECIDED", 409), Of(late));
        await r.Maker.RemoveAsync(made.LinkId, CancellationToken.None).ContinueWith(t => Assert.True(t.IsFaulted)); // a removed link is the same 404
    }

    /// <summary>Rejecting or withdrawing the FIRST revision removes the link, so a new request can be made.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstRevision_RejectedOrWithdrawn_RemovesTheLink(bool reject)
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None);

        if (reject)
        {
            await r.Checker.RejectAsync(made.RevisionId, null, CancellationToken.None);
        }
        else
        {
            await r.Maker.WithdrawAsync(made.RevisionId, CancellationToken.None);
        }

        Assert.Equal(reject ? "Rejected" : "Withdrawn", await StatusOfAsync(made.RevisionId));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L AND RemovedAt IS NOT NULL;", ("@L", made.LinkId)));
        Assert.Empty(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        var next = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None);
        Assert.NotEqual(made.LinkId, next.LinkId);
    }

    /// <summary>A required audit write that fails stops the change: nothing is created.</summary>
    [Fact]
    public async Task WhenTheRequiredAuditFails_NothingIsApplied()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        r.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None));

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE TenantId = @T;", ("@T", r.W.TenantId)));
    }

    // ------------------------------------------------------------------ who may do what

    /// <summary>Maker-checker in code: the requester can neither approve nor reject their own request, even holding connectors.publish.</summary>
    [Fact]
    public async Task MakerChecker_InCode()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None);
        var self = r.As(r.W.Maker, Manage, Publish);

        Assert.Equal(("MAKER_CHECKER", 403), Of(await RefusedAsync(self.ApproveAsync(made.RevisionId, null, CancellationToken.None))));
        Assert.Equal(("MAKER_CHECKER", 403), Of(await RefusedAsync(self.RejectAsync(made.RevisionId, null, CancellationToken.None))));
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));

        var view = await self.GetRevisionAsync(made.RevisionId, CancellationToken.None);
        Assert.False(view.CanApprove);
        Assert.Equal("You cannot approve your own request.", view.CannotApproveReason);
        Assert.True((await self.ListPendingAsync(CancellationToken.None)).Single(p => p.RevisionId == made.RevisionId).IsOwnRequest);
    }

    /// <summary>Maker-checker in SQL: bypassing the service, the store's approve with the requester as decider is refused by the database (the CHECK) and mapped to MAKER_CHECKER, never a 500.</summary>
    [Fact]
    public async Task MakerChecker_InSql_IsMappedNotA500()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None);

        var refused = await RefusedAsync(r.Store.ApproveAsync(r.W.TenantId, made.RevisionId, r.W.Maker, null, null, _ => null, CancellationToken.None));

        Assert.Equal(("MAKER_CHECKER", 403), Of(refused));
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));
        Assert.Null(await PointerOfAsync(made.LinkId));
    }

    /// <summary>Only project admins request or change a link: a plain member is 403 PROJECT_ADMIN_REQUIRED, a non-member is the same 404 as a missing project, "outside a project" needs a tenant Admin; the lists and choices follow.</summary>
    [Fact]
    public async Task OnlyProjectAdminsRequest()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        r.Access.Member(r.Stranger, r.W.ProjectA);
        var member = r.As(r.Stranger);
        var outsider = r.As(HeldUser(6));
        var command = new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null);

        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), Of(await RefusedAsync(member.RequestAsync(command, CancellationToken.None))));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(outsider.RequestAsync(command, CancellationToken.None))));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(r.Maker.RequestAsync(command with { ProjectId = Guid.NewGuid() }, CancellationToken.None)))); // a missing project: the same answer
        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), Of(await RefusedAsync(member.ListLinkableConnectionsAsync(r.W.ProjectA, CancellationToken.None))));
        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), Of(await RefusedAsync(member.GetChoicesAsync(conn.Id, r.W.ProjectA, CancellationToken.None))));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(outsider.GetChoicesAsync(conn.Id, r.W.ProjectA, CancellationToken.None))));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(outsider.ListForProjectAsync(r.W.ProjectA, CancellationToken.None))));
        Assert.Empty(await member.ListForProjectAsync(r.W.ProjectA, CancellationToken.None)); // a member may SEE the project's links

        // Outside a project: the project admin is refused, a tenant Admin may.
        var outside = command with { ProjectId = null };
        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), Of(await RefusedAsync(r.Maker.RequestAsync(outside, CancellationToken.None))));
        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), Of(await RefusedAsync(r.Maker.GetChoicesAsync(conn.Id, null, CancellationToken.None))));
        r.Access.TenantAdmin(r.Stranger);
        var created = await member.RequestAsync(outside, CancellationToken.None);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L AND ProjectId IS NULL;", ("@L", created.LinkId)));

        // A change needs the project admin too.
        var approved = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectB, asset);
        r.Access.Member(r.Stranger, r.W.ProjectB);
        var plain = r.As(HeldUser(7));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(plain.ChangeAsync(approved.LinkId, new ChangeLinkCommand(asset, "selected", new[] { "op_a" }), CancellationToken.None))));
    }

    /// <summary>The 404 rule: a missing or other-tenant connection, an other-tenant asset, a project asset of ANOTHER project and a missing link are all LINK_TARGET_NOT_FOUND.</summary>
    [Fact]
    public async Task ForeignAndMissingTargets_AreTheSame404()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var foreign = await Rig.NewAsync(HeldOtherTenant);
        var conn = await r.ConnectionAsync();
        var foreignConn = await foreign.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var foreignAsset = await foreign.AssetAsync("HttpApi", foreignConn.Scope);
        var projectBAsset = await r.AssetAsync("HttpApi", "b" + conn.Scope, r.W.ProjectB);
        var notFound = ("LINK_TARGET_NOT_FOUND", 404);

        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(foreignConn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(Guid.NewGuid(), r.W.ProjectA, asset, "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, foreignAsset, "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, projectBAsset, "all", null), CancellationToken.None)))); // another project's asset
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, Guid.NewGuid(), "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.ChangeAsync(Guid.NewGuid(), new ChangeLinkCommand(asset, "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Checker.GetRevisionAsync(Guid.NewGuid(), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Checker.ApproveAsync(Guid.NewGuid(), null, CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RemoveAsync(Guid.NewGuid(), CancellationToken.None))));

        // The other tenant's checker cannot see this tenant's request.
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None);
        Assert.Equal(notFound, Of(await RefusedAsync(foreign.Checker.GetRevisionAsync(made.RevisionId, CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(foreign.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None))));
        Assert.Empty(await foreign.Checker.ListPendingAsync(CancellationToken.None));
    }

    private const int RaceRounds = 6;

    /// <summary>Runs the actions on separate threads released by ONE barrier, so they truly overlap, and returns each action's label (a coded link refusal is its code).</summary>
    private static async Task<string[]> BarrierRaceAsync(params Func<Task<string>>[] actions)
    {
        using var go = new Barrier(actions.Length);
        return await Task.WhenAll(actions.Select(action => Task.Run(async () =>
        {
            go.SignalAndWait();
            try
            {
                return await action();
            }
            catch (ProjectConnectionLinkException ex)
            {
                return ex.Code;
            }
        })));
    }

    /// <summary>One live link per (connection, project) and one open change per link, also when requests race (QA-P02: released by a barrier, repeated).</summary>
    [Fact]
    public async Task OneLiveLink_OneOpenChange_AlsoUnderConcurrency()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset);
        Assert.Equal(("LINK_EXISTS", 409), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None))));

        for (var round = 0; round < RaceRounds; round++)
        {
            var raceConn = await r.ConnectionAsync();
            var raceAsset = await r.AssetAsync("HttpApi", raceConn.Scope);
            var results = await BarrierRaceAsync(Enumerable.Range(0, 5).Select<int, Func<Task<string>>>(_ => async () =>
            {
                await r.Maker.RequestAsync(new CreateLinkCommand(raceConn.Id, r.W.ProjectA, raceAsset, "all", null), CancellationToken.None);
                return "ok";
            }).ToArray());
            Assert.Equal(1, results.Count(x => x == "ok"));
            Assert.All(results.Where(x => x != "ok"), x => Assert.Equal("LINK_EXISTS", x));
        }

        for (var round = 0; round < RaceRounds; round++)
        {
            var c = await r.ConnectionAsync();
            var a = await r.AssetAsync("HttpApi", c.Scope);
            var link = await r.ApprovedLinkAsync(c.Id, r.W.ProjectA, a);
            var changes = await BarrierRaceAsync(Enumerable.Range(0, 5).Select<int, Func<Task<string>>>(i => async () =>
            {
                await r.Maker.ChangeAsync(link.LinkId, new ChangeLinkCommand(a, "selected", new[] { i % 2 == 0 ? "op_a" : "op_b" }), CancellationToken.None);
                return "ok";
            }).ToArray());
            Assert.Equal(1, changes.Count(x => x == "ok"));
            Assert.All(changes.Where(x => x != "ok"), x => Assert.Contains(x, new[] { "CHANGE_PENDING" }));
            Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId = @L AND Status = N'Pending';", ("@L", link.LinkId)));
        }
    }

    // ------------------------------------------------------------------ kind rule and login requirements

    /// <summary>D5: Microsoft 365 (mailbox over Graph) is never offered or accepted with a password login or an unstated kind; only a Microsoft 365 app. IMAP refuses a Microsoft 365 app; HttpApi too.</summary>
    [Fact]
    public async Task KindRule_Microsoft365NeverTakesAPasswordLogin()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var graph = await r.ConnectionAsync("Mailbox", "graph", "Mailbox", "{\"operations\":[]}", "graph");
        var imap = await r.ConnectionAsync("Mailbox", "imap", "Mailbox", "{\"operations\":[]}", "imap");
        var http = await r.ConnectionAsync();
        var password = await r.AssetAsync("Mailbox", "pw" + graph.Scope, null, "UsernamePassword");
        var unstated = await r.AssetAsync("Mailbox", "un" + graph.Scope);
        var app = await r.AssetAsync("Mailbox", "app" + graph.Scope, null, "Microsoft365App");
        var httpM365 = await r.AssetAsync("HttpApi", "hm" + http.Scope, null, "Microsoft365App");
        var kind = ("LOGIN_KIND_NOT_ACCEPTED", 400);

        Assert.Equal(kind, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(graph.Id, r.W.ProjectA, password, "all", null), CancellationToken.None))));
        Assert.Equal(kind, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(graph.Id, r.W.ProjectA, unstated, "all", null), CancellationToken.None))));
        Assert.Equal(kind, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(imap.Id, r.W.ProjectA, app, "all", null), CancellationToken.None))));
        Assert.Equal(kind, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(http.Id, r.W.ProjectA, httpM365, "all", null), CancellationToken.None))));

        var choices = await r.Maker.GetChoicesAsync(graph.Id, r.W.ProjectA, CancellationToken.None);
        Assert.Equal(new[] { app }, choices.Logins.Select(l => l.AssetId).ToArray());
        Assert.Equal("Microsoft 365 app", choices.OfferedKindLabel);
        Assert.Equal((true, null, "Microsoft365App"), (choices.CanAddLogin, choices.AddLoginReason, choices.OfferedKind)); // a Graph mailbox can add a Microsoft 365 app login
        var imapChoices = await r.Maker.GetChoicesAsync(imap.Id, r.W.ProjectA, CancellationToken.None);
        Assert.DoesNotContain(imapChoices.Logins, l => l.AssetId == app);
        Assert.Equal((true, null, "UsernamePassword"), (imapChoices.CanAddLogin, imapChoices.AddLoginReason, imapChoices.OfferedKind));
        Assert.Equal("ApiCredential", (await r.Maker.GetChoicesAsync(http.Id, r.W.ProjectA, CancellationToken.None)).OfferedKind);

        var ok = await r.Maker.RequestAsync(new CreateLinkCommand(graph.Id, r.W.ProjectA, app, "all", null), CancellationToken.None);
        Assert.Equal("WaitingForApproval", ok.Status);
    }

    /// <summary>D2/D5: a connection with a login pair needs one (LOGIN_REQUIRED); one without takes none (LOGIN_NOT_ALLOWED); the same asset id cannot serve a connection of another target type.</summary>
    [Fact]
    public async Task LoginRequiredOrNotAllowed_ByTheConnectionsPair()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var withPair = await r.ConnectionAsync();
        var noPair = await r.ConnectionAsync(target: null);
        var asset = await r.AssetAsync("HttpApi", withPair.Scope);
        var browserAsset = await r.AssetAsync("Browser", "b" + withPair.Scope);

        Assert.Equal(("LOGIN_REQUIRED", 400), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(withPair.Id, r.W.ProjectA, null, "all", null), CancellationToken.None))));
        Assert.Equal(("LOGIN_NOT_ALLOWED", 400), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(noPair.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None))));
        Assert.Equal(("LOGIN_KIND_NOT_ACCEPTED", 400), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(withPair.Id, r.W.ProjectA, browserAsset, "all", null), CancellationToken.None))));
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(noPair.Id, r.W.ProjectA, null, "all", null), CancellationToken.None);
        await r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);
        Assert.Null(Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None)).Login);
        var choices = await r.Maker.GetChoicesAsync(noPair.Id, r.W.ProjectA, CancellationToken.None);
        Assert.False(choices.NeedsLogin);
    }

    /// <summary>A connection that is archived or not approved yet cannot be linked (409 CONNECTION_NOT_ACTIVE).</summary>
    [Fact]
    public async Task ArchivedOrUnapprovedConnection_IsNotActive()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var draftOnly = await NewConnectionWithPairAsync(r.W, "HttpApi", conn.Scope, activate: false);
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", r.W.Maker), ("@C", conn.Id));

        Assert.Equal(("CONNECTION_NOT_ACTIVE", 409), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "all", null), CancellationToken.None))));
        Assert.Equal(("CONNECTION_NOT_ACTIVE", 409), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(draftOnly, r.W.ProjectA, asset, "all", null), CancellationToken.None))));
        Assert.Equal(("CONNECTION_NOT_ACTIVE", 409), Of(await RefusedAsync(r.Maker.GetChoicesAsync(conn.Id, r.W.ProjectA, CancellationToken.None))));
    }

    // ------------------------------------------------------------------ data scope

    /// <summary>D6: Selected operations are validated (400 OPERATION_UNKNOWN, DATA_SCOPE_INVALID), a connection with no operations is always "all", and an operation added to the connection LATER is not granted.</summary>
    [Fact]
    public async Task SelectedOperations_AreValidated_AndALaterOperationIsNotGranted()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var browser = await r.ConnectionAsync("Browser", "playwright", "Browser", "{}");
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var browserAsset = await r.AssetAsync("Browser", browser.Scope);
        CreateLinkCommand Command(string? scope, params string?[] keys) => new(conn.Id, r.W.ProjectA, asset, scope, keys);

        Assert.Equal(("OPERATION_UNKNOWN", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command("selected", "op_a", "nope"), CancellationToken.None))));
        Assert.Equal(("OPERATION_UNKNOWN", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command("selected", new string('x', 201)), CancellationToken.None))));
        Assert.Equal(("OPERATION_UNKNOWN", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command("selected", "op_a", null), CancellationToken.None))));
        Assert.Equal(("DATA_SCOPE_INVALID", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command("selected"), CancellationToken.None)))); // none picked
        Assert.Equal(("DATA_SCOPE_INVALID", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command("everything"), CancellationToken.None))));
        Assert.Equal(("DATA_SCOPE_INVALID", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command(null), CancellationToken.None))));
        Assert.Equal(("DATA_SCOPE_INVALID", 400), Of(await RefusedAsync(r.Maker.RequestAsync(Command("all", "op_a"), CancellationToken.None)))); // keys with "all"
        Assert.Equal(("DATA_SCOPE_INVALID", 400), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(browser.Id, r.W.ProjectA, browserAsset, "selected", new[] { "x" }), CancellationToken.None)))); // no operations to pick
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE TenantId = @T;", ("@T", r.W.TenantId)));

        var made = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset, "selected", "op_a");
        var choices = await r.Maker.GetChoicesAsync(conn.Id, r.W.ProjectB, CancellationToken.None);
        Assert.Equal(new[] { "op_a", "op_b" }, choices.Operations.Select(o => o.Key).ToArray());
        Assert.Equal(("Read invoices", "Operation (GET)"), (choices.Operations[0].DisplayName, choices.Operations[0].Kind));

        // The connection's definition gains a third operation in a newer Published version: the link still lists exactly op_a.
        var added = await NewVersionAsync(r.W.TenantId, conn.DefinitionId, r.W.Maker, 2, TwoOperations.Replace("]}", ",{\"key\":\"op_c\",\"displayName\":\"Read items\",\"http\":{\"method\":\"GET\",\"path\":\"/c\"}}]}"));
        await PublishVersionAsync(added, r.W.Checker);
        Assert.Contains("op_c", (await r.Maker.GetChoicesAsync(conn.Id, r.W.ProjectB, CancellationToken.None)).Operations.Select(o => o.Key));
        var row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal(("selected", 1), (row.DataScope, row.OperationCount));
        Assert.Equal(new[] { "op_a" }, (await r.Store.FindRevisionAsync(r.W.TenantId, Assert.Single(await r.Store.ListByProjectAsync(r.W.TenantId, r.W.ProjectA, CancellationToken.None)).ApprovedRevisionId!.Value, CancellationToken.None))!.Operations.ToArray());
        Assert.Equal(made.LinkId, row.LinkId);
    }

    // ------------------------------------------------------------------ SE-P01 provenance

    /// <summary>SE-P01: an asset (shared or of project A) that points at the login pair registered for ANOTHER project is LINK_TARGET_NOT_FOUND at request, whichever asset names it; the choices do not offer it.</summary>
    [Fact]
    public async Task Provenance_APairRegisteredForAnotherProject_IsRefusedAtRequest_AndNotOffered()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.SqlAsync();
        var pair = FixedTestData.UniqueName("p2login");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Relational', @S, @U, @P);", ("@T", r.W.TenantId), ("@S", pair), ("@U", r.W.Maker), ("@P", r.W.ProjectB));
        var p2Asset = await r.AssetAsync("Relational", pair, r.W.ProjectB);
        var sharedPointingAtIt = await r.AssetAsync("Relational", pair);
        var forgedForA = await r.AssetAsync("Relational", pair, r.W.ProjectA);
        var notFound = ("LINK_TARGET_NOT_FOUND", 404);

        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, p2Asset, "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, sharedPointingAtIt, "all", null), CancellationToken.None))));
        Assert.Equal(notFound, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, forgedForA, "all", null), CancellationToken.None))));
        var offered = (await r.Maker.GetChoicesAsync(conn.Id, r.W.ProjectA, CancellationToken.None)).Logins.Select(l => l.AssetId).ToList();
        Assert.DoesNotContain(sharedPointingAtIt, offered);
        Assert.DoesNotContain(forgedForA, offered);
        Assert.DoesNotContain(p2Asset, offered);

        // Project B itself may use its own login through the project asset.
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectB, p2Asset, "all", null), CancellationToken.None);
        Assert.Equal("WaitingForApproval", made.Status);
    }

    /// <summary>SE-P01 cases (b), (c) and (d): a login registered for this project, a tenant login through a SHARED asset only, and a pair in no registry row through a shared asset only.</summary>
    [Fact]
    public async Task Provenance_AllowedCases()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.SqlAsync();
        var ownPair = FixedTestData.UniqueName("own");
        var tenantPair = FixedTestData.UniqueName("ten");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Relational', @S, @U, @P);", ("@T", r.W.TenantId), ("@S", ownPair), ("@U", r.W.Maker), ("@P", r.W.ProjectA));
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Relational', @S, @U);", ("@T", r.W.TenantId), ("@S", tenantPair), ("@U", r.W.Maker));
        var projectLogin = await r.AssetAsync("Relational", ownPair, r.W.ProjectA); // (b)
        var tenantLoginShared = await r.AssetAsync("Relational", tenantPair); // (c) through a shared asset
        var tenantLoginProjectAsset = await r.AssetAsync("Relational", tenantPair, r.W.ProjectA); // (c) through a project asset: refused
        var unregistered = await r.AssetAsync("Relational", FixedTestData.UniqueName("free")); // (d) shared
        var unregisteredProjectAsset = await r.AssetAsync("Relational", FixedTestData.UniqueName("freep"), r.W.ProjectA); // (d) through a project asset: refused

        var a = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, projectLogin, "all", null), CancellationToken.None);
        await r.Maker.WithdrawAsync(a.RevisionId, CancellationToken.None);
        var b = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, tenantLoginShared, "all", null), CancellationToken.None);
        await r.Maker.WithdrawAsync(b.RevisionId, CancellationToken.None);
        var c = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, unregistered, "all", null), CancellationToken.None);
        await r.Maker.WithdrawAsync(c.RevisionId, CancellationToken.None);
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, tenantLoginProjectAsset, "all", null), CancellationToken.None))));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, unregisteredProjectAsset, "all", null), CancellationToken.None))));
    }

    /// <summary>SE-P16 / case (a): when the connection's OWN pair happens to be a login registered for another project, links that use that exact pair stay valid (the connection's approved login), and the approval view says so.</summary>
    [Fact]
    public async Task Provenance_TheConnectionsOwnPair_TakesPrecedence()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var pair = FixedTestData.UniqueName("own");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Relational', @S, @U, @P);", ("@T", r.W.TenantId), ("@S", pair), ("@U", r.W.Maker), ("@P", r.W.ProjectB));
        var conn = await r.SqlAsync(pair);
        var shared = await r.AssetAsync("Relational", pair);

        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, shared, "all", null), CancellationToken.None);
        var view = await r.Checker.GetRevisionAsync(made.RevisionId, CancellationToken.None);
        await LinkLoginEvidenceSupport.RecordReadOnlyIfRelationalAsync(r.W.TenantId, r.W.Maker, made.RevisionId);
        await r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);

        Assert.Equal("This connection's own login", view.LoginOrigin);
        Assert.Equal("Approved", await StatusOfAsync(made.RevisionId));
    }

    /// <summary>SE-P01 at approval: a pending revision FORGED straight into SQL (an asset of project A pointing at project B's login pair) is refused by the approval re-check as LINK_CHANGED and stays Pending.</summary>
    [Fact]
    public async Task Provenance_AForgedPendingRevision_IsRefusedAtApproval()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.SqlAsync();
        var pair = FixedTestData.UniqueName("forged");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Relational', @S, @U, @P);", ("@T", r.W.TenantId), ("@S", pair), ("@U", r.W.Maker), ("@P", r.W.ProjectB));
        var forgedAsset = await r.AssetAsync("Relational", pair, r.W.ProjectA);
        var link = await NewLinkAsync(r.W, conn.Id, r.W.ProjectA);
        var revision = await NewPendingRevisionAsync(r.W, link, 1, forgedAsset, "Relational", pair);
        await LinkLoginEvidenceSupport.RecordReadOnlyIfRelationalAsync(r.W.TenantId, r.W.Maker, revision); // read-only evidence exists, so the refusal below is the provenance re-check, not the login rule

        var refused = await RefusedAsync(r.Checker.ApproveAsync(revision, null, CancellationToken.None));

        Assert.Equal(("LINK_CHANGED", 409), Of(refused));
        Assert.Equal("Pending", await StatusOfAsync(revision));
        Assert.Null(await PointerOfAsync(link));
    }

    // ------------------------------------------------------------------ SE-P10 approval re-checks and races

    private static async Task<(Rig R, Conn C, Guid Asset, LinkRequestedView Made)> PendingAsync(string dataScope = "all", params string[] operations)
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, dataScope, operations), CancellationToken.None);
        return (r, conn, asset, made);
    }

    /// <summary>SE-P10: every difference since the request is 409 LINK_CHANGED and the revision stays Pending: connection archived, asset pair changed, asset kind no longer accepted, asset deleted-from-credentials, operation no longer offered, project of the asset changed.</summary>
    [Fact]
    public async Task Approval_Rechecks_EverythingInsideTheTransaction()
    {
        // The connection was archived.
        var (r, conn, asset, made) = await PendingAsync();
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", r.W.Maker), ("@C", conn.Id));
        Assert.Equal(("LINK_CHANGED", 409), Of(await RefusedAsync(r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None))));
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));

        // The asset now points at another pair.
        (r, conn, asset, made) = await PendingAsync();
        await ExecAsync("UPDATE assets.Assets SET CredentialScopeName = @S WHERE AssetId = @A;", ("@S", FixedTestData.UniqueName("moved")), ("@A", asset));
        Assert.Equal(("LINK_CHANGED", 409), Of(await RefusedAsync(r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None))));

        // The asset's kind is no longer one the connection accepts.
        (r, conn, asset, made) = await PendingAsync();
        await ExecAsync("UPDATE assets.Assets SET CredentialKind = N'Microsoft365App' WHERE AssetId = @A;", ("@A", asset));
        Assert.Equal(("LINK_CHANGED", 409), Of(await RefusedAsync(r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None))));

        // The asset moved to another project.
        (r, conn, asset, made) = await PendingAsync();
        await ExecAsync("UPDATE assets.Assets SET ProjectId = @P WHERE AssetId = @A;", ("@P", r.W.ProjectB), ("@A", asset));
        Assert.Equal(("LINK_CHANGED", 409), Of(await RefusedAsync(r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None))));

        // A picked operation is no longer offered by the definition's latest Published version.
        (r, conn, asset, made) = await PendingAsync("selected", "op_a", "op_b");
        var shrunk = await NewVersionAsync(r.W.TenantId, conn.DefinitionId, r.W.Maker, 2, "{\"operations\":[{\"key\":\"op_a\",\"displayName\":\"Read invoices\",\"http\":{\"method\":\"GET\",\"path\":\"/a\"}}]}");
        await PublishVersionAsync(shrunk, r.W.Checker);
        Assert.Equal(("LINK_CHANGED", 409), Of(await RefusedAsync(r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None))));
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));
    }

    /// <summary>SE-P10: the store compares the approved pointer it read: a stale value is LINK_CHANGED (also for a change request), and nothing is written.</summary>
    [Fact]
    public async Task StalePointer_IsLinkChanged_ForApprovalAndForANewChange()
    {
        var (r, conn, asset, made) = await PendingAsync();
        var stale = await RefusedAsync(r.Store.ApproveAsync(r.W.TenantId, made.RevisionId, r.W.Checker, null, Guid.NewGuid(), _ => null, CancellationToken.None));
        Assert.Equal(("LINK_CHANGED", 409), Of(stale));
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));

        await r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);
        var change = await RefusedAsync(r.Store.AddRevisionAsync(
            new NewRevisionRequest(r.W.TenantId, made.LinkId, Guid.NewGuid(), r.W.Maker, "ChangeData", Guid.NewGuid(), null, "All", Array.Empty<string>()), CancellationToken.None));
        Assert.Equal(("LINK_CHANGED", 409), Of(change));
    }

    /// <summary>SE-P10 races: two approvals of one revision give exactly one winner and ALREADY_DECIDED for the rest; approve and remove racing leave a consistent link (removed, nothing Pending, never an uncoded failure).</summary>
    [Fact]
    public async Task Races_ApproveTwice_AndApproveAgainstRemove()
    {
        for (var round = 0; round < RaceRounds; round++)
        {
            var (r, conn, asset, made) = await PendingAsync();
            var results = await BarrierRaceAsync(Enumerable.Range(0, 4).Select<int, Func<Task<string>>>(_ => async () =>
            {
                await r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);
                return "ok";
            }).ToArray());
            Assert.Equal(1, results.Count(x => x == "ok"));
            Assert.All(results.Where(x => x != "ok"), x => Assert.Equal("ALREADY_DECIDED", x));
            Assert.Equal(made.RevisionId.ToString(), (await PointerOfAsync(made.LinkId))!, ignoreCase: true);
        }

        for (var round = 0; round < RaceRounds; round++)
        {
            var second = await PendingAsync();
            var outcome = await BarrierRaceAsync(
                async () =>
                {
                    await second.R.Checker.ApproveAsync(second.Made.RevisionId, null, CancellationToken.None);
                    return "approved";
                },
                async () =>
                {
                    await second.R.Maker.RemoveAsync(second.Made.LinkId, CancellationToken.None);
                    return "removed";
                });
            Assert.Contains(outcome[0], new[] { "approved", "ALREADY_DECIDED", "LINK_CHANGED" });
            Assert.Equal("removed", outcome[1]);
            Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L AND RemovedAt IS NOT NULL;", ("@L", second.Made.LinkId)));
            Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId = @L AND Status = N'Pending';", ("@L", second.Made.LinkId)));
        }
    }

    /// <summary>QA-P02: the approval of a Pending change races a NEW change request on the same link (barrier, repeated). The approval always succeeds; the new request either loses (CHANGE_PENDING when it saw the open change, LINK_CHANGED when the pointer moved under it) or wins on top of the newly approved revision. After every round the link points at its one Approved revision and has at most one Pending, and a recorded new change was built on the newly approved revision, never the old one.</summary>
    [Fact]
    public async Task Race_ApproveAgainstChange_KeepsTheApprovedPointerConsistent_AndAtMostOnePending()
    {
        var outcomes = new Dictionary<string, int>();
        for (var round = 0; round < RaceRounds; round++)
        {
            var r = await Rig.NewAsync(HeldTenant);
            var conn = await r.ConnectionAsync();
            var asset = await r.AssetAsync("HttpApi", conn.Scope);
            var link = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset);
            var first = await r.Maker.ChangeAsync(link.LinkId, new ChangeLinkCommand(asset, "selected", new[] { "op_a" }), CancellationToken.None);

            var results = await BarrierRaceAsync(
                async () =>
                {
                    await r.Checker.ApproveAsync(first.RevisionId, null, CancellationToken.None);
                    return "approved";
                },
                async () =>
                {
                    await r.Maker.ChangeAsync(link.LinkId, new ChangeLinkCommand(asset, "selected", new[] { "op_b" }), CancellationToken.None);
                    return "changed";
                });

            Assert.Equal("approved", results[0]);
            Assert.Contains(results[1], new[] { "changed", "CHANGE_PENDING", "LINK_CHANGED" });
            Assert.Equal(first.RevisionId.ToString(), (await PointerOfAsync(link.LinkId))!, ignoreCase: true);
            Assert.Equal("Approved", await StatusOfAsync(first.RevisionId));
            Assert.Equal("Superseded", await StatusOfAsync(link.RevisionId));
            Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId = @L AND Status = N'Approved';", ("@L", link.LinkId)));
            var pending = await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId = @L AND Status = N'Pending';", ("@L", link.LinkId));
            Assert.Equal(results[1] == "changed" ? 1 : 0, pending);
            outcomes[results[1]] = outcomes.GetValueOrDefault(results[1]) + 1;
        }

        Assert.Equal(RaceRounds, outcomes.Values.Sum());
    }

    /// <summary>A decision comment longer than 1,000 characters or holding a NUL is 400 COMMENT_INVALID.</summary>
    [Fact]
    public async Task CommentRules()
    {
        var (r, _, _, made) = await PendingAsync();

        Assert.Equal(("COMMENT_INVALID", 400), Of(await RefusedAsync(r.Checker.ApproveAsync(made.RevisionId, new string('x', 1001), CancellationToken.None))));
        Assert.Equal(("COMMENT_INVALID", 400), Of(await RefusedAsync(r.Checker.RejectAsync(made.RevisionId, "bad\0comment", CancellationToken.None))));
        await r.Checker.ApproveAsync(made.RevisionId, new string('x', 1000), CancellationToken.None);
    }

    /// <summary>Withdrawing: only the requester or a tenant Admin (403 WITHDRAW_NOT_ALLOWED otherwise); a decided revision is ALREADY_DECIDED.</summary>
    [Fact]
    public async Task Withdraw_IsForTheRequesterOrATenantAdmin()
    {
        var (r, _, _, made) = await PendingAsync();
        Assert.Equal(("WITHDRAW_NOT_ALLOWED", 403), Of(await RefusedAsync(r.As(r.Stranger).WithdrawAsync(made.RevisionId, CancellationToken.None))));
        r.Access.TenantAdmin(r.Stranger);
        await r.As(r.Stranger).WithdrawAsync(made.RevisionId, CancellationToken.None);
        Assert.Equal("Withdrawn", await StatusOfAsync(made.RevisionId));
        Assert.Equal(("ALREADY_DECIDED", 409), Of(await RefusedAsync(r.Maker.WithdrawAsync(made.RevisionId, CancellationToken.None))));
    }

    /// <summary>Remove: a project admin, a tenant Admin or a connectors.publish holder; a member who reaches the project is 403, an outsider the same 404.</summary>
    [Fact]
    public async Task Remove_WhoMay()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var made = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset);
        r.Access.Member(r.Stranger, r.W.ProjectA);
        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), Of(await RefusedAsync(r.As(r.Stranger).RemoveAsync(made.LinkId, CancellationToken.None))));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(await RefusedAsync(r.As(HeldUser(6)).RemoveAsync(made.LinkId, CancellationToken.None))));
        await r.As(HeldUser(7), Publish).RemoveAsync(made.LinkId, CancellationToken.None); // a publish holder may take access away
        Assert.Empty(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
    }

    // ------------------------------------------------------------------ visibility, views, usage

    /// <summary>SE-P08: publish holders see every link in full; manage holders see reachable projects in full and others by project name only ("Project login", no asset id, every action false); a caller with neither gets 404.</summary>
    [Fact]
    public async Task ConnectionSide_Visibility()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var assetB = await r.AssetAsync("HttpApi", "b" + conn.Scope);
        var a = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset);
        var b = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectB, assetB);
        r.Access.Member(r.Stranger, r.W.ProjectA); // reaches only project A

        var publish = await r.As(r.W.Checker, Publish).ListForConnectionAsync(conn.Id, CancellationToken.None);
        Assert.Equal(2, publish.Count);
        Assert.All(publish, row => Assert.NotNull(row.Login!.AssetId));
        Assert.All(publish, row => Assert.True(row.CanRemove));

        var manage = await r.As(r.Stranger, Manage).ListForConnectionAsync(conn.Id, CancellationToken.None);
        var full = manage.Single(x => x.LinkId == a.LinkId);
        var hidden = manage.Single(x => x.LinkId == b.LinkId);
        Assert.Equal(asset, full.Login!.AssetId);
        Assert.Null(hidden.Login!.AssetId);
        Assert.Equal(("Project login", "project"), (hidden.Login.Name, hidden.Login.Scope));
        Assert.Equal((await ProjectNameAsync(r.W.ProjectB)), hidden.Project!.Name); // the project NAME is shown
        Assert.Equal((false, false, false), (hidden.CanChange, hidden.CanWithdraw, hidden.CanRemove));
        Assert.False(full.CanChange && full.CanRemove); // a plain member administers nothing

        var none = await RefusedAsync(r.As(r.Stranger).ListForConnectionAsync(conn.Id, CancellationToken.None));
        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(none));
        Assert.Equal(404, (await RefusedAsync(r.As(r.Stranger, Manage).ListForConnectionAsync(Guid.NewGuid(), CancellationToken.None))).Status);
    }

    /// <summary>The approval view: origin by pair, "also reaches" BY PAIR (other connections and links, not this link), the previous login and data of a change, the requester's display name ("Unknown user" for a non-member), the pending queue.</summary>
    [Fact]
    public async Task ApprovalView_ShowsOriginAlsoReachesAndPrevious()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.SqlAsync();
        var sharedPair = FixedTestData.UniqueName("sh");
        var projectPair = FixedTestData.UniqueName("pl");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Relational', @S, @U, @P);", ("@T", r.W.TenantId), ("@S", projectPair), ("@U", r.W.Maker), ("@P", r.W.ProjectA));
        var shared = await r.AssetAsync("Relational", sharedPair);
        var projectLogin = await r.AssetAsync("Relational", projectPair, r.W.ProjectA);

        // Another connection (Draft revision) and another project's link already use the shared pair.
        var otherConn = await r.SqlAsync(sharedPair);
        var otherLinkConn = await r.SqlAsync();
        await r.ApprovedLinkAsync(otherLinkConn.Id, r.W.ProjectB, shared);

        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, shared, "all", null), CancellationToken.None);
        var view = await r.Checker.GetRevisionAsync(made.RevisionId, CancellationToken.None);

        Assert.Equal(("Shared login", "Create", "Pending", true), (view.LoginOrigin, view.ChangeKind, view.Status, view.CanApprove));
        Assert.Contains(view.AlsoReaches, x => x.Via == "connection" && x.ConnectionName == otherConn.Name);
        var projectBName = await ProjectNameAsync(r.W.ProjectB);
        Assert.Contains(view.AlsoReaches, x => x.Via == "link" && x.ConnectionName == otherLinkConn.Name && x.ProjectName == projectBName);
        Assert.DoesNotContain(view.AlsoReaches, x => x.ConnectionName == conn.Name && x.Via == "link"); // not itself
        Assert.Equal(await DisplayNameAsync(r.W.Maker), view.RequestedBy.DisplayName);
        Assert.Null(view.PreviousLogin);
        Assert.Equal((await ProjectNameAsync(r.W.ProjectA), "all"), (view.Project!.Name, view.DataScope.Mode));

        // A change: the previous login and data come from the approved revision; a project login says so.
        await LinkLoginEvidenceSupport.RecordReadOnlyIfRelationalAsync(r.W.TenantId, r.W.Maker, made.RevisionId);
        await r.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);
        var change = await r.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(projectLogin, "selected", new[] { "op_b" }), CancellationToken.None);
        var changeView = await r.Checker.GetRevisionAsync(change.RevisionId, CancellationToken.None);
        Assert.Equal(("Project login of " + await ProjectNameAsync(r.W.ProjectA), shared, "ChangeLoginAndData"), (changeView.LoginOrigin, changeView.PreviousLogin!.AssetId, changeView.ChangeKind));
        Assert.Equal(("all", "selected", 2), (changeView.PreviousDataScope!.Mode, changeView.DataScope.Mode, changeView.DataScope.TotalOperations));
        Assert.Equal("op_b", Assert.Single(changeView.DataScope.Operations).Key);
        Assert.Contains(await r.Checker.ListPendingAsync(CancellationToken.None), p => p.RevisionId == change.RevisionId && !p.IsOwnRequest);

        // A requester who is not a member of the tenant shows as "Unknown user".
        await ExecAsync("DELETE FROM tenancy.TenantUsers WHERE TenantId = @T AND UserId = @U;", ("@T", r.W.TenantId), ("@U", r.W.Maker));
        Assert.Equal("Unknown user", (await r.Checker.GetRevisionAsync(change.RevisionId, CancellationToken.None)).RequestedBy.DisplayName);
    }

    /// <summary>Approvals need connectors.publish: without it the view, the queue, approve and reject are 403 (the catalog's authorization refusal).</summary>
    [Fact]
    public async Task ApprovalRoutes_NeedPublish()
    {
        var (r, _, _, made) = await PendingAsync();
        var manager = r.As(r.W.Checker, Manage);

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => manager.GetRevisionAsync(made.RevisionId, CancellationToken.None));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => manager.ListPendingAsync(CancellationToken.None));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => manager.ApproveAsync(made.RevisionId, null, CancellationToken.None));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => manager.RejectAsync(made.RevisionId, null, CancellationToken.None));
        Assert.Equal("Pending", await StatusOfAsync(made.RevisionId));
    }

    /// <summary>The choices list the project's and the shared logins (the connection's own first), name their scope and kind label; and report why a login cannot be added.</summary>
    [Fact]
    public async Task Choices_ListLoginsOperationsAndAddAbility()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var sql = await r.ConnectionAsync("Relational", "SqlServer", "Relational", TwoOperations.Replace("\"http\":{\"method\":\"GET\",\"path\":\"/a\"}", "\"kind\":\"readTable\""));
        var own = await r.AssetAsync("Relational", sql.Scope, null, "UsernamePassword");
        var zeta = await r.AssetAsync("Relational", "zeta" + sql.Scope, null, "UsernamePassword");
        var projectOne = await r.AssetAsync("Relational", "alpha" + sql.Scope, r.W.ProjectA);
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Relational', @S, @U, @P);", ("@T", r.W.TenantId), ("@S", "alpha" + sql.Scope), ("@U", r.W.Maker), ("@P", r.W.ProjectA)); // a login added for project A
        var unregisteredProjectAsset = await r.AssetAsync("Relational", "gamma" + sql.Scope, r.W.ProjectA); // a project asset whose pair no registry row names: not offered (SE-P01 case d)
        var projectTwo = await r.AssetAsync("Relational", "beta" + sql.Scope, r.W.ProjectB);
        var http = await r.ConnectionAsync();

        var choices = await r.Maker.GetChoicesAsync(sql.Id, r.W.ProjectA, CancellationToken.None);

        Assert.Equal(own, choices.Logins[0].AssetId); // the connection's own login first
        Assert.True(choices.Logins[0].IsConnectionLogin);
        Assert.Contains(choices.Logins, l => l.AssetId == zeta && l.Scope == "shared" && l.KindLabel == "SQL login");
        Assert.Contains(choices.Logins, l => l.AssetId == projectOne && l.Scope == "project" && l.KindLabel == "Credential");
        Assert.DoesNotContain(choices.Logins, l => l.AssetId == unregisteredProjectAsset);
        Assert.DoesNotContain(choices.Logins, l => l.AssetId == projectTwo); // another project's asset is never offered
        Assert.Equal(("Table", "Operation (GET)"), (choices.Operations[0].Kind, choices.Operations[1].Kind));
        Assert.Equal((true, true, null, "SQL login", "UsernamePassword"), (choices.NeedsLogin, choices.CanAddLogin, choices.AddLoginReason, choices.OfferedKindLabel, choices.OfferedKind));

        r.Logins.CanStore = false; // the store no longer matters: logins carry no value
        var again = await r.Maker.GetChoicesAsync(sql.Id, r.W.ProjectA, CancellationToken.None);
        Assert.Equal((true, null), (again.CanAddLogin, again.AddLoginReason));
        Assert.Equal("LOGIN_TYPE_NOT_SUPPORTED", (await r.Maker.GetChoicesAsync(http.Id, r.W.ProjectA, CancellationToken.None)).AddLoginReason);
    }

    /// <summary>The project side reports usage: workflows that pin a tool on the connection and intakes on it; and linkable connections exclude already linked ones.</summary>
    [Fact]
    public async Task ProjectSide_UsedByAndLinkableConnections()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var scope = FixedTestData.UniqueName("used");
        var used = await NewConnectionWithPairAsync(r.W, "HttpApi", scope);
        await SetActivePointerAsync(used);
        var spare = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", scope);
        var (_, toolVersion) = await NewToolOnConnectionAsync(r.W, used);
        var (_, agentVersion) = await NewAgentWithToolsAsync(r.W, toolVersion);
        await NewWorkflowAsync(r.W, r.W.ProjectA, PinGraph("agent.invoke", "AgentVersionId", agentVersion.ToString("D")));
        await NewWorkflowAsync(r.W, r.W.ProjectB, PinGraph("agent.invoke", "AgentVersionId", agentVersion.ToString("D"))); // another project: not counted
        await NewIntakeAsync(r.W, r.W.ProjectA, used);
        await r.ApprovedLinkAsync(used, r.W.ProjectA, asset);

        var row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal((1, 1), (row.UsedBy.Workflows, row.UsedBy.Intakes));

        var linkable = await r.Maker.ListLinkableConnectionsAsync(r.W.ProjectA, CancellationToken.None);
        Assert.Contains(linkable, c => c.ConnectionId == spare.Id);
        Assert.DoesNotContain(linkable, c => c.ConnectionId == used);
    }

    /// <summary>SE-P07: the store counts the live links that froze a pair (the connection approval view warns the approver with this number).</summary>
    [Fact]
    public async Task CountLinksUsingPair_CountsLiveApprovedLinksOnly()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var a = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset);
        await r.ApprovedLinkAsync(conn.Id, r.W.ProjectB, asset);
        Assert.Equal(2, await r.Store.CountLinksUsingPairAsync(r.W.TenantId, conn.Id, "HttpApi", conn.Scope, CancellationToken.None));

        await r.Maker.RemoveAsync(a.LinkId, CancellationToken.None);

        Assert.Equal(1, await r.Store.CountLinksUsingPairAsync(r.W.TenantId, conn.Id, "HttpApi", conn.Scope.ToUpperInvariant(), CancellationToken.None));
        Assert.Equal(0, await r.Store.CountLinksUsingPairAsync(r.W.TenantId, conn.Id, "HttpApi", "nothing", CancellationToken.None));
        Assert.Equal(0, await r.Store.CountLinksUsingPairAsync(Guid.NewGuid(), conn.Id, "HttpApi", conn.Scope, CancellationToken.None));
    }

    /// <summary>The rate limit: 20 requests and changes per user per window, then 429 LINK_RATE_LIMITED (the sliding window forgets old hits).</summary>
    [Fact]
    public async Task RateLimit_20PerWindow()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var clock = new FakeClock();
        r.Limiter = new SlidingWindowProjectLinkRateLimiter(clock);
        var empty = new CreateLinkCommand(Guid.Empty, r.W.ProjectA, null, "all", null);

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(404, (await RefusedAsync(r.Maker.RequestAsync(empty, CancellationToken.None))).Status);
        }

        var limited = await RefusedAsync(r.Maker.RequestAsync(empty, CancellationToken.None));
        Assert.Equal(("LINK_RATE_LIMITED", 429), Of(limited));
        Assert.Equal(404, (await RefusedAsync(r.As(r.Stranger).RequestAsync(empty, CancellationToken.None))).Status); // per user
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(404, (await RefusedAsync(r.Maker.RequestAsync(empty, CancellationToken.None))).Status);
    }

    // ------------------------------------------------------------------ revision cycle 1

    /// <summary>Replaces a connection's login on its own revisions: the Active revision becomes Superseded and a new revision with the new pair becomes Active; optionally a third revision with another pair is Discarded.</summary>
    private static async Task ReplaceConnectionLoginAsync(Rig r, Conn conn, string newScope, string? discardedScope = null)
    {
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE ConnectionId = @C AND Status = N'Active';", ("@C", conn.Id));
        var next = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 2, N'Draft', N'https://api.example.test/v1', N'HttpApi', @CS, @A);",
            ("@R", next), ("@C", conn.Id), ("@T", r.W.TenantId), ("@CS", newScope), ("@A", r.W.Maker));
        await ActivateRevisionAsync(next, r.W.Checker);
        await SetActivePointerAsync(conn.Id);
        if (discardedScope is not null)
        {
            var draft = Guid.NewGuid();
            await ExecAsync(
                "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 3, N'Draft', N'https://api.example.test/v1', N'HttpApi', @CS, @A);",
                ("@R", draft), ("@C", conn.Id), ("@T", r.W.TenantId), ("@CS", discardedScope), ("@A", r.W.Maker));
            await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Discarded' WHERE RevisionId = @R;", ("@R", draft));
        }
    }

    /// <summary>SE-A03: a pair equal to a Superseded or Discarded revision pair of the connection (a login it replaced) that differs from the Active pair is refused at request (400 LOGIN_REPLACED_ON_CONNECTION), at change, at approval (a forged Pending row is LINK_CHANGED) and is not offered in the choices; the Active pair still works.</summary>
    [Fact]
    public async Task ReplacedConnectionLogin_IsRefusedAtRequestChangeAndApproval_AndNotOffered()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var oldScope = conn.Scope;
        var activeScope = FixedTestData.UniqueName("new");
        var discardedScope = FixedTestData.UniqueName("disc");
        await ReplaceConnectionLoginAsync(r, conn, activeScope, discardedScope);
        var oldAsset = await r.AssetAsync("HttpApi", oldScope);
        var discardedAsset = await r.AssetAsync("HttpApi", discardedScope);
        var activeAsset = await r.AssetAsync("HttpApi", activeScope);
        var replaced = ("LOGIN_REPLACED_ON_CONNECTION", 400);

        Assert.Equal(replaced, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, oldAsset, "all", null), CancellationToken.None))));
        Assert.Equal(replaced, Of(await RefusedAsync(r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, discardedAsset, "all", null), CancellationToken.None))));
        var offered = (await r.Maker.GetChoicesAsync(conn.Id, r.W.ProjectA, CancellationToken.None)).Logins.Select(l => l.AssetId).ToList();
        Assert.DoesNotContain(oldAsset, offered);
        Assert.DoesNotContain(discardedAsset, offered);
        Assert.Contains(activeAsset, offered);

        var link = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, activeAsset);
        var change = await RefusedAsync(r.Maker.ChangeAsync(link.LinkId, new ChangeLinkCommand(oldAsset, "all", null), CancellationToken.None));
        Assert.Equal(replaced, Of(change));

        // A Pending revision forged straight into SQL with the replaced pair is refused by the approval re-check.
        var forgedLink = await NewLinkAsync(r.W, conn.Id, r.W.ProjectB);
        var forged = await NewPendingRevisionAsync(r.W, forgedLink, 1, oldAsset, "HttpApi", oldScope);
        Assert.Equal(("LINK_CHANGED", 409), Of(await RefusedAsync(r.Checker.ApproveAsync(forged, null, CancellationToken.None))));
        Assert.Equal("Pending", await StatusOfAsync(forged));

        // The text of the refusal names no pair, asset or login.
        Assert.DoesNotContain(oldScope, change.Message);
    }

    /// <summary>SE-A04 and contract gap 1: link rows (connection side and project side) carry operations and approvedRevisionId; a hidden row (a project the caller cannot reach) carries NO pending revision id, no operations and no approved revision id.</summary>
    [Fact]
    public async Task Rows_CarryOperationsAndApprovedRevisionId_AndAHiddenRowRevealsNone()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync();
        var asset = await r.AssetAsync("HttpApi", conn.Scope);
        var assetB = await r.AssetAsync("HttpApi", "b" + conn.Scope);
        var a = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectA, asset, "selected", "op_b", "op_a");
        var b = await r.ApprovedLinkAsync(conn.Id, r.W.ProjectB, assetB, "selected", "op_a");
        var pendingB = await r.Maker.ChangeAsync(b.LinkId, new ChangeLinkCommand(assetB, "selected", new[] { "op_b" }), CancellationToken.None);
        r.Access.Member(r.Stranger, r.W.ProjectA);

        var publish = await r.As(r.W.Checker, Publish).ListForConnectionAsync(conn.Id, CancellationToken.None);
        var rowA = publish.Single(x => x.LinkId == a.LinkId);
        var rowB = publish.Single(x => x.LinkId == b.LinkId);
        Assert.Equal(new[] { "op_a", "op_b" }, rowA.Operations.ToArray());
        Assert.Equal(a.RevisionId, rowA.ApprovedRevisionId);
        Assert.Equal(new[] { "op_a" }, rowB.Operations.ToArray());
        Assert.Equal((b.RevisionId, pendingB.RevisionId), (rowB.ApprovedRevisionId, rowB.PendingRevisionId));

        var hiddenRows = await r.As(r.Stranger, Manage).ListForConnectionAsync(conn.Id, CancellationToken.None);
        var hidden = hiddenRows.Single(x => x.LinkId == b.LinkId);
        Assert.Null(hidden.PendingRevisionId);
        Assert.Empty(hidden.Operations);
        Assert.Null(hidden.ApprovedRevisionId);
        Assert.Equal(new[] { "op_a", "op_b" }, hiddenRows.Single(x => x.LinkId == a.LinkId).Operations.ToArray());

        var side = await r.Maker.ListForProjectAsync(r.W.ProjectB, CancellationToken.None);
        var sideRow = side.Single();
        Assert.Equal(new[] { "op_a" }, sideRow.Operations.ToArray());
        Assert.Equal((b.RevisionId, pendingB.RevisionId), (sideRow.ApprovedRevisionId, sideRow.PendingRevisionId));

        // An All link has no keys.
        var conn2 = await r.ConnectionAsync();
        var allLink = await r.ApprovedLinkAsync(conn2.Id, r.W.ProjectA, await r.AssetAsync("HttpApi", conn2.Scope));
        var allRow = (await r.Maker.ListForConnectionAsync(conn2.Id, CancellationToken.None)).Single();
        Assert.Empty(allRow.Operations);
        Assert.Equal(allLink.RevisionId, allRow.ApprovedRevisionId);
    }

    internal const string DataManifest = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},"operations":[
         {"key":"read_orders","displayName":"Read Orders","description":"Reads rows of dbo.Orders (read-only).","kind":"readTable","objectKind":"table","object":{"schema":"dbo","name":"Orders"},"columns":[{"name":"OrderId","type":"int"}],"keyColumns":["OrderId"]},
         {"key":"vendor_by_id","displayName":"Vendor by id","description":"Finds one vendor with its open orders.","kind":"approvedQuery","sql":"SELECT v.VendorId FROM dbo.Vendors v INNER JOIN dbo.Orders o ON o.VendorId = v.VendorId WHERE v.VendorId = @id",
          "parameters":[{"name":"id","type":"integer","required":true}],"columns":[{"name":"VendorId","type":"int"}]}]}
        """;

    /// <summary>SE-B19: in the link APPROVAL view each Selected key shows its description and what it reads (a table's own object, a query's parsed sources); the choices keep their own shape without them.</summary>
    [Fact]
    public async Task ApprovalView_ShowsDescriptionAndReadsFromOfSelectedKeys()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync("Relational", "SqlServer", "Relational", DataManifest);
        var asset = await r.AssetAsync("Relational", conn.Scope, null, "UsernamePassword");
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, asset, "selected", new[] { "vendor_by_id", "read_orders" }), CancellationToken.None);

        var view = await r.Checker.GetRevisionAsync(made.RevisionId, CancellationToken.None);

        var query = view.DataScope.Operations.Single(o => o.Key == "vendor_by_id");
        Assert.Equal(("Query", "Finds one vendor with its open orders."), (query.KindLabel, query.Description));
        Assert.Equal(new[] { "dbo.Vendors", "dbo.Orders" }, query.ReadsFrom!.OrderByDescending(x => x == "dbo.Vendors").ToArray());
        var table = view.DataScope.Operations.Single(o => o.Key == "read_orders");
        Assert.Equal(("Table", "Reads rows of dbo.Orders (read-only)."), (table.KindLabel, table.Description));
        Assert.Equal(new[] { "dbo.Orders" }, table.ReadsFrom);
        var choices = await r.Maker.GetChoicesAsync(conn.Id, r.W.ProjectB, CancellationToken.None);
        Assert.Equal(new[] { "read_orders", "vendor_by_id" }, choices.Operations.Select(o => o.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray()); // the choices keep their shape: no description, no reads-from
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
