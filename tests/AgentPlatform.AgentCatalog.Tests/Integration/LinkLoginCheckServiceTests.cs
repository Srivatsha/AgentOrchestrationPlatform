// File: LinkLoginCheckServiceTests.cs
// [DB] build-project-connections-b, slice L3 (owner-requested revision 2026-11-27: a project link's login must meet the same read-only rule as the connection's own login) against the REAL
// ProjectConnectionLinkService over the REAL SqlProjectConnectionLinkStore on the test database named by AGENTPLATFORM_TEST_DATABASE (migration 0074 applied). Project reach and the audit seam are the
// fakes of ProjectConnectionLinkServiceTests (the HTTP audit rows and the permission matrix are proven in the Gateway test project). The Runner is not started: a test plays it with plain SQL
// (LinkLoginEvidenceSupport). Proven here:
//   * the check request: the job names the connection's ACTIVE revision and the link revision, the REQUIRED audit facts name the job before the row exists; every 409 code; the one 404; the
//     per-minute and hourly 429 (advisory, with no Granted record and no job); an audit store that is down inserts nothing;
//   * reading a job: status, fixed message, the job's own verdict; any miss is the same 404;
//   * the revision view: verdict notChecked / readOnly / canWrite / unchecked, evidence bound to (pair + Active destination) so an earlier revision with the same pair counts and a new pair or another
//     destination does not, canCheck and cannotCheckCode, approvalBlocked;
//   * the approval rule: refused for can-write, unchecked and no evidence; allowed for read-only; a Selected list of tables only, and a non-Relational connection, are unaffected; a link approved
//     without evidence (as carried-over links are) keeps its approval and a change to it needs evidence; the approval TRANSACTION repeats the rule when the early check was stale;
//   * the freeze: a login change is a NEW revision and no statement changes a revision's pair, so the pair cannot change while a job is open.

using System.Reflection;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.LinkLoginEvidenceSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectConnectionLinkServiceTests;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Link login check request, read, evidence view and approval rule over real SQL.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class LinkLoginCheckServiceTests : SettingsTenantTests
{
    /// <summary>The foreign-revision test needs a second tenant with durable rows of its own, so the class holds Test Isolation too.</summary>
    protected override bool WithOther => true;

    private const string BlockedMessage = "This project's login can change data. Ask your DBA for a read-only login, then check the login again.";
    private const string OnlyTables = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},"operations":[
         {"key":"read_orders","displayName":"Read Orders","description":"Reads rows of dbo.Orders (read-only).","kind":"readTable","objectKind":"table","object":{"schema":"dbo","name":"Orders"},"columns":[{"name":"OrderId","type":"int"}],"keyColumns":["OrderId"]}]}
        """;

    /// <summary>One arranged scenario: a Relational connection with its own login, a project login of the link and a Pending request.</summary>
    private sealed record Scenario(Rig Rig, Conn Connection, Guid Login, LinkRequestedView Made)
    {
        public Guid Tenant => Rig.W.TenantId;

        public Guid Checker => Rig.W.Checker;
    }

    /// <summary>Test helper: a refusal as (code, status).</summary>
    private static (string Code, int Status) Of(ProjectConnectionLinkException ex) => (ex.Code, ex.Status);

    /// <summary>Test helper: runs a task expected to be refused by the link service.</summary>
    private static async Task<ProjectConnectionLinkException> RefusedAsync(Task task) => await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => task);

    /// <summary>Test helper: the single-value text of a statement.</summary>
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

    /// <summary>Test helper: builds the world, a Relational connection and a Pending link request with a login of its own pair.</summary>
    private static async Task<Scenario> NewAsync(string dataScope = "all", string manifest = ProjectConnectionLinkServiceTests.DataManifest, string[]? operations = null, bool ownLogin = true, Guid? inTenant = null)
    {
        var r = await Rig.NewAsync(inTenant ?? HeldTenant);
        var conn = await r.ConnectionAsync("Relational", "SqlServer", ownLogin ? "Relational" : null, manifest);
        var login = ownLogin ? await r.AssetAsync("Relational", FixedTestData.UniqueName("lnk"), null, "UsernamePassword") : Guid.Empty;
        var made = await r.Maker.RequestAsync(new CreateLinkCommand(conn.Id, r.W.ProjectA, ownLogin ? login : null, dataScope, operations), CancellationToken.None);
        return new Scenario(r, conn, login, made);
    }

    /// <summary>Test helper: the checker's view of a revision.</summary>
    private static Task<LinkRevisionView> ViewAsync(Scenario s, Guid? revision = null) => s.Rig.Checker.GetRevisionAsync(revision ?? s.Made.RevisionId, CancellationToken.None);

    /// <summary>Test helper: records a read-only check for the revision.</summary>
    private static Task<Guid> ReadOnlyAsync(Scenario s, Guid? revision = null) => RecordCheckAsync(s.Tenant, s.Rig.W.Maker, revision ?? s.Made.RevisionId, null);

    /// <summary>Test helper: the audit-facts list of a request through the recording audit.</summary>
    private static int Required(Scenario s) => s.Rig.Audit.Required.Count;

    // ------------------------------------------------------------------ the check request

    /// <summary>The job names the connection's ACTIVE revision and the link revision, starts Pending, and the REQUIRED audit facts name the same job, revision, link, connection and pair pointer.</summary>
    [Fact]
    public async Task Request_InsertsTheJobOnTheActiveRevision_AndAuditsItBeforehand()
    {
        var s = await NewAsync();
        var before = Required(s);

        var accepted = await s.Rig.Checker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None);

        var active = await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", s.Connection.Id));
        Assert.Equal("LinkLoginCheck", await TextAsync("SELECT JobKind FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)));
        Assert.Equal(active, await TextAsync("SELECT CONVERT(NVARCHAR(40), RevisionId) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)), ignoreCase: true);
        Assert.Equal(s.Made.RevisionId.ToString(), await TextAsync("SELECT CONVERT(NVARCHAR(40), LinkRevisionId) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)), ignoreCase: true);
        Assert.Equal(s.Rig.W.Checker.ToString(), await TextAsync("SELECT CONVERT(NVARCHAR(40), RequestedBy) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)), ignoreCase: true);
        Assert.Equal(before + 1, Required(s));
        var facts = s.Rig.Audit.Required[^1];
        Assert.Equal((s.Made.LinkId, s.Made.RevisionId, s.Connection.Id, s.Rig.W.ProjectA, accepted.JobId), (facts.LinkId, facts.RevisionId, facts.ConnectionId, facts.ProjectId, facts.JobId));
        Assert.Equal(("Relational", "Create"), (facts.TargetType, facts.ChangeKind));
        Assert.Equal(s.Login, facts.AssetId);
    }

    /// <summary>An archived connection, a connection with no Active revision, a connection of another engine, a revision that is no longer open, a removed link, a connection with no login of its own and an open job are each a 409 with their code and NO job.</summary>
    [Fact]
    public async Task Request_Refusals_AreCodedConflicts_WithNoJob()
    {
        // Archived.
        var archived = await NewAsync();
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", archived.Rig.W.Maker), ("@C", archived.Connection.Id));
        Assert.Equal(("CONNECTION_ARCHIVED", 409), Of(await RefusedAsync(archived.Rig.Checker.RequestLoginCheckAsync(archived.Made.RevisionId, CancellationToken.None))));

        // No Active revision (the pointer is cleared as the owner).
        var notActive = await NewAsync();
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;", ("@C", notActive.Connection.Id));
        Assert.Equal(("CONNECTION_NOT_ACTIVE", 409), Of(await RefusedAsync(notActive.Rig.Checker.RequestLoginCheckAsync(notActive.Made.RevisionId, CancellationToken.None))));

        // Another engine.
        var rest = await Rig.NewAsync(HeldTenant);
        var http = await rest.ConnectionAsync();
        var httpLogin = await rest.AssetAsync("HttpApi", FixedTestData.UniqueName("h"));
        var httpMade = await rest.Maker.RequestAsync(new CreateLinkCommand(http.Id, rest.W.ProjectA, httpLogin, "all", null), CancellationToken.None);
        Assert.Equal(("NOT_RELATIONAL", 409), Of(await RefusedAsync(rest.Checker.RequestLoginCheckAsync(httpMade.RevisionId, CancellationToken.None))));

        // A revision that is no longer open (rejected) and a removed link.
        var rejected = await NewAsync();
        await rejected.Rig.Checker.RejectAsync(rejected.Made.RevisionId, null, CancellationToken.None);
        Assert.Equal(("LINK_LOGIN_NOT_AVAILABLE", 409), Of(await RefusedAsync(rejected.Rig.Checker.RequestLoginCheckAsync(rejected.Made.RevisionId, CancellationToken.None))));
        var removed = await NewAsync();
        await removed.Rig.Maker.RemoveAsync(removed.Made.LinkId, CancellationToken.None);
        Assert.Equal(("LINK_LOGIN_NOT_AVAILABLE", 409), Of(await RefusedAsync(removed.Rig.Checker.RequestLoginCheckAsync(removed.Made.RevisionId, CancellationToken.None))));

        // A connection with no login of its own cannot be checked (the Broker needs its pair).
        var noLogin = await NewAsync(ownLogin: false);
        Assert.Equal(("LINK_LOGIN_NOT_AVAILABLE", 409), Of(await RefusedAsync(noLogin.Rig.Checker.RequestLoginCheckAsync(noLogin.Made.RevisionId, CancellationToken.None))));

        // One open job per connection.
        var open = await NewAsync();
        await open.Rig.Checker.RequestLoginCheckAsync(open.Made.RevisionId, CancellationToken.None);
        Assert.Equal(("JOB_OPEN", 409), Of(await RefusedAsync(open.Rig.Checker.RequestLoginCheckAsync(open.Made.RevisionId, CancellationToken.None))));

        foreach (var s in new[] { archived, notActive, rejected, removed, noLogin })
        {
            Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", s.Connection.Id)));
        }

        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", open.Connection.Id)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", http.Id)));
        Assert.DoesNotContain(archived.Rig.Audit.Required, f => f.JobId is not null);
    }

    /// <summary>A missing revision and another tenant's revision are the same 404 (LINK_TARGET_NOT_FOUND), for both the request and the read.</summary>
    [Fact]
    public async Task Request_And_Read_ForeignOrMissing_AreTheSame404()
    {
        var a = await NewAsync();
        var b = await NewAsync(inTenant: HeldOtherTenant);
        var job = await b.Rig.Checker.RequestLoginCheckAsync(b.Made.RevisionId, CancellationToken.None);

        var missing = await RefusedAsync(a.Rig.Checker.RequestLoginCheckAsync(Guid.NewGuid(), CancellationToken.None));
        var foreign = await RefusedAsync(a.Rig.Checker.RequestLoginCheckAsync(b.Made.RevisionId, CancellationToken.None));
        var foreignRead = await RefusedAsync(a.Rig.Checker.GetLoginCheckAsync(b.Made.RevisionId, job.JobId, CancellationToken.None));
        var otherRevisionRead = await RefusedAsync(b.Rig.Checker.GetLoginCheckAsync(a.Made.RevisionId, job.JobId, CancellationToken.None));
        var missingRead = await RefusedAsync(b.Rig.Checker.GetLoginCheckAsync(b.Made.RevisionId, Guid.NewGuid(), CancellationToken.None));

        Assert.All(new[] { missing, foreign, foreignRead, otherRevisionRead, missingRead }, e => Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), Of(e)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", b.Connection.Id)));
    }

    /// <summary>Only a holder of connectors.publish can request or read a check (a maker with connectors.manage only is refused).</summary>
    [Fact]
    public async Task Request_NeedsConnectorsPublish()
    {
        var s = await NewAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => s.Rig.Maker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None));
        await Assert.ThrowsAnyAsync<Exception>(() => s.Rig.Maker.GetLoginCheckAsync(s.Made.RevisionId, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", s.Connection.Id)));
    }

    /// <summary>The per-minute limit (10 requests per user) is 429 TEST_RATE_LIMITED: advisory, so only a refusal (no Granted audit record) and no job.</summary>
    [Fact]
    public async Task Request_PerMinuteLimit_Is429_WithoutAGrantedRecord()
    {
        var s = await NewAsync();
        for (var i = 0; i < 10; i++)
        {
            await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, null);
        }

        var before = Required(s);
        var limited = await RefusedAsync(s.Rig.Checker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None));

        Assert.Equal(("TEST_RATE_LIMITED", 429), Of(limited));
        Assert.Equal(before, Required(s));
        Assert.Equal(10, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", s.Connection.Id)));
    }

    /// <summary>The hourly limits: the 21st check of a user and the 101st of a tenant in a rolling hour are 429 LINK_LOGIN_CHECK_RATE_LIMITED with no Granted record and no new job; checks older than an hour do not count.</summary>
    [Fact]
    public async Task Request_HourlyLimits_PerUserAndPerTenant()
    {
        var perUser = await NewAsync();
        for (var i = 0; i < LinkLoginRule.PerUserPerHour; i++)
        {
            await RecordCheckAsync(perUser.Tenant, perUser.Checker, perUser.Made.RevisionId, null, requestedMinutesAgo: 10);
        }

        var before = Required(perUser);
        var limited = await RefusedAsync(perUser.Rig.Checker.RequestLoginCheckAsync(perUser.Made.RevisionId, CancellationToken.None));
        Assert.Equal(("LINK_LOGIN_CHECK_RATE_LIMITED", 429), Of(limited));
        Assert.Equal(before, Required(perUser));
        Assert.Equal(LinkLoginRule.PerUserPerHour, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", perUser.Connection.Id)));

        // Older than an hour does not count: the same user is accepted once the old ones are out of the window (the held tenant's job rows are cleared first, so only 20 checks of 61 minutes ago are left).
        await ClearLimitRowsAsync();
        var aged = await NewAsync();
        for (var i = 0; i < LinkLoginRule.PerUserPerHour; i++)
        {
            await RecordCheckAsync(aged.Tenant, aged.Checker, aged.Made.RevisionId, null, requestedMinutesAgo: 61);
        }

        Assert.NotEqual(Guid.Empty, (await aged.Rig.Checker.RequestLoginCheckAsync(aged.Made.RevisionId, CancellationToken.None)).JobId);

        // Per tenant: 100 checks by others (the maker holds the rest); the checker has none of its own (the held tenant's job rows are cleared first).
        await ClearLimitRowsAsync();
        var perTenant = await NewAsync();
        for (var i = 0; i < LinkLoginRule.PerTenantPerHour; i++)
        {
            await RecordCheckAsync(perTenant.Tenant, perTenant.Rig.W.Maker, perTenant.Made.RevisionId, null, requestedMinutesAgo: 10);
        }

        var tenantLimited = await RefusedAsync(perTenant.Rig.Checker.RequestLoginCheckAsync(perTenant.Made.RevisionId, CancellationToken.None));
        Assert.Equal(("LINK_LOGIN_CHECK_RATE_LIMITED", 429), Of(tenantLimited));
    }

    /// <summary>An audit store that is down means no job: the REQUIRED record is written first and a failure stops the request.</summary>
    [Fact]
    public async Task Request_WhenTheAuditStoreIsDown_InsertsNoJob()
    {
        var s = await NewAsync();
        s.Rig.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Rig.Checker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None));

        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C;", ("@C", s.Connection.Id)));
    }

    // ------------------------------------------------------------------ reading a job

    /// <summary>A job reads as its status, fixed outcome message and its own verdict: Pending (none), read-only, can-write, unchecked and a failure (fixed text, none).</summary>
    [Fact]
    public async Task Read_ReportsStatusMessageAndVerdict()
    {
        var s = await NewAsync();
        var pending = await s.Rig.Checker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None);
        var open = await s.Rig.Checker.GetLoginCheckAsync(s.Made.RevisionId, pending.JobId, CancellationToken.None);
        Assert.Equal(("Pending", null, null, null, "none"), (open.Status, open.OutcomeCode, open.Message, open.CheckedAt, open.Verdict));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J;", ("@J", pending.JobId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', TestedTargetSha256 = @H WHERE JobId = @J;", ("@J", pending.JobId), ("@H", (await ReadTargetAsync(s.Made.RevisionId)).Hash()));

        var readOnly = await s.Rig.Checker.GetLoginCheckAsync(s.Made.RevisionId, pending.JobId, CancellationToken.None);
        var canWrite = await s.Rig.Checker.GetLoginCheckAsync(s.Made.RevisionId, await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, "LOGIN_CAN_WRITE,LOGIN_CAN_ALTER"), CancellationToken.None);
        var unchecked_ = await s.Rig.Checker.GetLoginCheckAsync(s.Made.RevisionId, await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, "LOGIN_RIGHTS_UNKNOWN"), CancellationToken.None);
        var failed = await s.Rig.Checker.GetLoginCheckAsync(s.Made.RevisionId, await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, null, "Failed", "DB_LOGIN_FAILED", "none"), CancellationToken.None);

        Assert.Equal(("Completed", "OK", null, "readOnly"), (readOnly.Status, readOnly.OutcomeCode, readOnly.Message, readOnly.Verdict));
        Assert.NotNull(readOnly.CheckedAt);
        Assert.Equal("canWrite", canWrite.Verdict);
        Assert.Equal("unchecked", unchecked_.Verdict);
        Assert.Equal(("Failed", "DB_LOGIN_FAILED", "none"), (failed.Status, failed.OutcomeCode, failed.Verdict));
        Assert.False(string.IsNullOrWhiteSpace(failed.Message));
    }

    // ------------------------------------------------------------------ the revision view

    /// <summary>The view's evidence block: not checked at first; then read-only, can-write and unchecked as the newest matching check says (the newest wins); checkedAt is set once there is evidence.</summary>
    [Fact]
    public async Task View_ShowsTheNewestMatchingVerdict()
    {
        var s = await NewAsync();
        var none = await ViewAsync(s);
        Assert.Equal(("notChecked", null, false, true, null), (none.LoginCheck!.Verdict, none.LoginCheck.CheckedAt, none.LoginCheck.JobOpen, none.LoginCheck.CanCheck, none.LoginCheck.CannotCheckCode));
        Assert.True(none.ApprovalBlocked);
        Assert.Equal(("WRITABLE_LOGIN_NOT_ALLOWED", BlockedMessage), (none.ApprovalBlockedCode, none.ApprovalBlockedMessage));

        await ReadOnlyAsync(s);
        var readOnly = await ViewAsync(s);
        Assert.Equal("readOnly", readOnly.LoginCheck!.Verdict);
        Assert.NotNull(readOnly.LoginCheck.CheckedAt);
        Assert.False(readOnly.ApprovalBlocked);
        Assert.Null(readOnly.ApprovalBlockedCode);
        Assert.Null(readOnly.ApprovalBlockedMessage);

        await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, "LOGIN_IS_SYSADMIN", completedSecondsFromNow: 5);
        var canWrite = await ViewAsync(s);
        Assert.Equal(("canWrite", true), (canWrite.LoginCheck!.Verdict, canWrite.ApprovalBlocked));

        await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, "LOGIN_RIGHTS_UNKNOWN", completedSecondsFromNow: 10);
        var unknown = await ViewAsync(s);
        Assert.Equal(("unchecked", true), (unknown.LoginCheck!.Verdict, unknown.ApprovalBlocked));

        await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, null, completedSecondsFromNow: 15);
        Assert.Equal(("readOnly", false), ((await ViewAsync(s)).LoginCheck!.Verdict, (await ViewAsync(s)).ApprovalBlocked));
    }

    /// <summary>Evidence is bound to (the revision's pair + the connection's ACTIVE destination): a check of the same link's EARLIER revision with the same pair counts for a later revision; a NEW pair does not; a check stored for another destination does not; a failed or hash-less check does not.</summary>
    [Fact]
    public async Task View_EvidenceIsBoundToThePairAndTheActiveDestination()
    {
        var s = await NewAsync();
        await ReadOnlyAsync(s);
        await s.Rig.Checker.ApproveAsync(s.Made.RevisionId, null, CancellationToken.None);

        // Same login, different data: a new revision with the same pair is covered by the earlier revision's check.
        var sameLogin = await s.Rig.Maker.ChangeAsync(s.Made.LinkId, new ChangeLinkCommand(s.Login, "selected", new[] { "read_orders" }), CancellationToken.None);
        Assert.Equal("readOnly", (await ViewAsync(s, sameLogin.RevisionId)).LoginCheck!.Verdict);
        await s.Rig.Maker.WithdrawAsync(sameLogin.RevisionId, CancellationToken.None);

        // A new pair is not covered.
        var otherLogin = await s.Rig.AssetAsync("Relational", FixedTestData.UniqueName("swap"), null, "UsernamePassword");
        var swapped = await s.Rig.Maker.ChangeAsync(s.Made.LinkId, new ChangeLinkCommand(otherLogin, "all", null), CancellationToken.None);
        var swappedView = await ViewAsync(s, swapped.RevisionId);
        Assert.Equal(("notChecked", true), (swappedView.LoginCheck!.Verdict, swappedView.ApprovalBlocked));

        // A check recorded for ANOTHER destination (as when the connection's Active destination changed after the check) is not evidence.
        var target = await ReadTargetAsync(swapped.RevisionId);
        await RecordCheckAsync(s.Tenant, s.Checker, swapped.RevisionId, null, hash: WriteRightsTarget.Hash(target.TargetType, target.ScopeName, target.Server!, target.Port, "OtherDatabase"));
        Assert.Equal("notChecked", (await ViewAsync(s, swapped.RevisionId)).LoginCheck!.Verdict);

        // A failed check, and a completed one that stored no hash, are not evidence either.
        await RecordCheckAsync(s.Tenant, s.Checker, swapped.RevisionId, null, "Failed", "DB_LOGIN_FAILED");
        await RecordCheckAsync(s.Tenant, s.Checker, swapped.RevisionId, null, hash: "none");
        Assert.Equal("notChecked", (await ViewAsync(s, swapped.RevisionId)).LoginCheck!.Verdict);

        // The real hash finally counts.
        await ReadOnlyAsync(s, swapped.RevisionId);
        Assert.Equal("readOnly", (await ViewAsync(s, swapped.RevisionId)).LoginCheck!.Verdict);
    }

    /// <summary>canCheck and cannotCheckCode: an open job, another engine, an archived connection and a decided revision each say why; jobOpen follows the connection's open job.</summary>
    [Fact]
    public async Task View_CanCheckAndWhyNot()
    {
        var s = await NewAsync();
        var job = await s.Rig.Checker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None);
        var open = (await ViewAsync(s)).LoginCheck!;
        Assert.Equal((true, false, "JOB_OPEN"), (open.JobOpen, open.CanCheck, open.CannotCheckCode));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J;", ("@J", job.JobId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Failed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'DB_LOGIN_FAILED' WHERE JobId = @J;", ("@J", job.JobId));
        Assert.Equal((false, true, null), ((await ViewAsync(s)).LoginCheck!.JobOpen, (await ViewAsync(s)).LoginCheck!.CanCheck, (await ViewAsync(s)).LoginCheck!.CannotCheckCode));

        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", s.Rig.W.Maker), ("@C", s.Connection.Id));
        Assert.Equal("CONNECTION_ARCHIVED", (await ViewAsync(s)).LoginCheck!.CannotCheckCode);

        var rest = await Rig.NewAsync(HeldTenant);
        var http = await rest.ConnectionAsync();
        var httpMade = await rest.Maker.RequestAsync(new CreateLinkCommand(http.Id, rest.W.ProjectA, await rest.AssetAsync("HttpApi", FixedTestData.UniqueName("h")), "all", null), CancellationToken.None);
        var httpView = await rest.Checker.GetRevisionAsync(httpMade.RevisionId, CancellationToken.None);
        Assert.Equal(("notChecked", false, "NOT_RELATIONAL", false), (httpView.LoginCheck!.Verdict, httpView.LoginCheck.CanCheck, httpView.LoginCheck.CannotCheckCode, httpView.ApprovalBlocked));
    }

    // ------------------------------------------------------------------ the approval rule

    /// <summary>Approval is refused 409 WRITABLE_LOGIN_NOT_ALLOWED with the exact message for a can-write check, an unchecked one and no evidence at all; the revision stays Pending and no Granted record is written.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("LOGIN_CAN_WRITE")]
    [InlineData("LOGIN_CAN_ALTER")]
    [InlineData("LOGIN_CAN_EXECUTE")]
    [InlineData("LOGIN_IS_SYSADMIN")]
    [InlineData("LOGIN_RIGHTS_UNKNOWN")]
    public async Task Approve_IsRefused_ForCanWriteUncheckedAndNoEvidence(string warnings)
    {
        var s = await NewAsync();
        if (warnings != "none")
        {
            await RecordCheckAsync(s.Tenant, s.Checker, s.Made.RevisionId, warnings);
        }

        var before = Required(s);
        var refused = await RefusedAsync(s.Rig.Checker.ApproveAsync(s.Made.RevisionId, null, CancellationToken.None));

        Assert.Equal(("WRITABLE_LOGIN_NOT_ALLOWED", 409, BlockedMessage), (refused.Code, refused.Status, refused.Message));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.Made.RevisionId)));
        Assert.Equal(before, Required(s));
    }

    /// <summary>A read-only check lets the approval through (all the existing rules unchanged): the revision is Approved and the pointer moves.</summary>
    [Fact]
    public async Task Approve_IsAllowed_ForReadOnlyEvidence()
    {
        var s = await NewAsync();
        await ReadOnlyAsync(s);

        await s.Rig.Checker.ApproveAsync(s.Made.RevisionId, null, CancellationToken.None);

        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.Made.RevisionId)));
    }

    /// <summary>The rule applies to every kind of change that reaches approval: a login change and a data change that adds a query are refused without evidence for the NEW pair, and allowed once it exists.</summary>
    [Fact]
    public async Task Approve_AppliesToLoginAndDataChanges()
    {
        var s = await NewAsync("selected", operations: new[] { "read_orders" });
        await s.Rig.Checker.ApproveAsync(s.Made.RevisionId, null, CancellationToken.None); // tables only: no evidence needed

        var withQuery = await s.Rig.Maker.ChangeAsync(s.Made.LinkId, new ChangeLinkCommand(s.Login, "selected", new[] { "read_orders", "vendor_by_id" }), CancellationToken.None);
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", (await RefusedAsync(s.Rig.Checker.ApproveAsync(withQuery.RevisionId, null, CancellationToken.None))).Code);
        await ReadOnlyAsync(s, withQuery.RevisionId);
        await s.Rig.Checker.ApproveAsync(withQuery.RevisionId, null, CancellationToken.None);

        var otherLogin = await s.Rig.AssetAsync("Relational", FixedTestData.UniqueName("swap"), null, "UsernamePassword");
        var swapped = await s.Rig.Maker.ChangeAsync(s.Made.LinkId, new ChangeLinkCommand(otherLogin, "selected", new[] { "read_orders", "vendor_by_id" }), CancellationToken.None);
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", (await RefusedAsync(s.Rig.Checker.ApproveAsync(swapped.RevisionId, null, CancellationToken.None))).Code);
        await ReadOnlyAsync(s, swapped.RevisionId);
        await s.Rig.Checker.ApproveAsync(swapped.RevisionId, null, CancellationToken.None);
        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", swapped.RevisionId)));
    }

    /// <summary>A Selected list of tables and views only never runs a query, so no evidence is needed; "all data" can use any query the connection has or later gets, so it still needs evidence even when the connection has tables only today.</summary>
    [Fact]
    public async Task Approve_SelectedTablesOnly_IsUnaffected_ButAllStillNeedsEvidence()
    {
        var tables = await NewAsync("selected", operations: new[] { "read_orders" });
        var view = await ViewAsync(tables);
        Assert.False(view.ApprovalBlocked);
        await tables.Rig.Checker.ApproveAsync(tables.Made.RevisionId, null, CancellationToken.None);
        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", tables.Made.RevisionId)));

        var all = await NewAsync("all", OnlyTables);
        Assert.True((await ViewAsync(all)).ApprovalBlocked);
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", (await RefusedAsync(all.Rig.Checker.ApproveAsync(all.Made.RevisionId, null, CancellationToken.None))).Code);
    }

    /// <summary>A connection of another engine is unaffected: no evidence is asked for and approval proceeds exactly as before.</summary>
    [Fact]
    public async Task Approve_HttpConnection_IsUnaffected()
    {
        var rest = await Rig.NewAsync(HeldTenant);
        var http = await rest.ConnectionAsync();
        var made = await rest.Maker.RequestAsync(new CreateLinkCommand(http.Id, rest.W.ProjectA, await rest.AssetAsync("HttpApi", FixedTestData.UniqueName("h")), "all", null), CancellationToken.None);

        Assert.False((await rest.Checker.GetRevisionAsync(made.RevisionId, CancellationToken.None)).ApprovalBlocked);
        await rest.Checker.ApproveAsync(made.RevisionId, null, CancellationToken.None);

        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", made.RevisionId)));
    }

    /// <summary>A link approved before this rule existed (no evidence, like a carried-over one) keeps its approval and is listed as Approved; any change to it goes through approval and needs evidence.</summary>
    [Fact]
    public async Task Approve_ALinkWithoutEvidence_KeepsRunning_ButItsChangeNeedsEvidence()
    {
        var r = await Rig.NewAsync(HeldTenant);
        var conn = await r.ConnectionAsync("Relational", "SqlServer", "Relational", ProjectConnectionLinkServiceTests.DataManifest);
        var login = await r.AssetAsync("Relational", FixedTestData.UniqueName("own"), null, "UsernamePassword");
        var targetType = await TextAsync("SELECT CredentialTargetType FROM assets.Assets WHERE AssetId = @A;", ("@A", login));
        var scope = await TextAsync("SELECT CredentialScopeName FROM assets.Assets WHERE AssetId = @A;", ("@A", login));
        var link = await ProjectLinkTestSupport.NewLinkAsync(r.W, conn.Id, r.W.ProjectA);
        var approved = await ProjectLinkTestSupport.NewPendingRevisionAsync(r.W, link, 1, login, targetType, scope, "All");
        await ProjectLinkTestSupport.ApproveAsync(r.W, approved); // approved by plain SQL, with no check: how a carried-over link stands
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", approved), ("@L", link));

        var row = Assert.Single(await r.Maker.ListForProjectAsync(r.W.ProjectA, CancellationToken.None));
        Assert.Equal("Approved", row.Status);

        var change = await r.Maker.ChangeAsync(link, new ChangeLinkCommand(login, "selected", new[] { "vendor_by_id" }), CancellationToken.None);
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", (await RefusedAsync(r.Checker.ApproveAsync(change.RevisionId, null, CancellationToken.None))).Code);
        await RecordCheckAsync(r.W.TenantId, r.W.Maker, change.RevisionId, null);
        await r.Checker.ApproveAsync(change.RevisionId, null, CancellationToken.None);
        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", change.RevisionId)));
    }

    /// <summary>A forwarding proxy over the store whose FIRST evidence read answers ReadOnly (a stale early check); everything else, including the approval transaction's own read, is real.</summary>
    public class StaleEvidenceProxy : DispatchProxy
    {
        public IProjectConnectionLinkStore Inner { get; set; } = null!;

        public int EvidenceReads { get; set; }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IProjectConnectionLinkStore.ReadLoginEvidenceAsync) && EvidenceReads++ == 0)
            {
                return Task.FromResult(new LinkLoginEvidence(LoginRightsVerdict.ReadOnly, DateTime.UtcNow, false));
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }
    }

    /// <summary>The approval TRANSACTION is the authority: when the early check was stale (it saw read-only evidence that is not there), the transaction reads the evidence again under its locks and refuses 409 WRITABLE_LOGIN_NOT_ALLOWED; the revision stays Pending.</summary>
    [Fact]
    public async Task Approve_TheTransactionRepeatsTheRule_WhenTheEarlyCheckWasStale()
    {
        var s = await NewAsync();
        var proxy = DispatchProxy.Create<IProjectConnectionLinkStore, StaleEvidenceProxy>();
        ((StaleEvidenceProxy)(object)proxy).Inner = s.Rig.Store;
        var service = new ProjectConnectionLinkService(proxy, s.Rig.Access, s.Rig.Audit, s.Rig.Limiter, s.Rig.Logins, GuardFor(s.Tenant, s.Checker, new[] { "connectors.publish" }), NullLogger<ProjectConnectionLinkService>.Instance);

        var before = Required(s);
        var refused = await RefusedAsync(service.ApproveAsync(s.Made.RevisionId, null, CancellationToken.None));

        Assert.Equal(("WRITABLE_LOGIN_NOT_ALLOWED", 409, BlockedMessage), (refused.Code, refused.Status, refused.Message));
        Assert.Equal(1, ((StaleEvidenceProxy)(object)proxy).EvidenceReads);
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.Made.RevisionId)));
        Assert.Equal(before + 1, Required(s)); // the early check passed, so the Granted record was written; the transaction refused (the pipeline adds the Denied row)
    }

    // ------------------------------------------------------------------ the freeze

    /// <summary>A login change is a NEW revision (the old revision's pair is untouched, also while a job is open on it), and no statement can change a revision's pair: the immutability trigger refuses it.</summary>
    [Fact]
    public async Task Freeze_AJobsPairCannotChange_ALoginChangeIsANewRevision()
    {
        var s = await NewAsync();
        await ReadOnlyAsync(s);
        await s.Rig.Checker.ApproveAsync(s.Made.RevisionId, null, CancellationToken.None);
        var pairBefore = await TextAsync("SELECT CredentialScopeName FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.Made.RevisionId));
        var job = await s.Rig.Checker.RequestLoginCheckAsync(s.Made.RevisionId, CancellationToken.None);

        var otherLogin = await s.Rig.AssetAsync("Relational", FixedTestData.UniqueName("swap"), null, "UsernamePassword");
        var swapped = await s.Rig.Maker.ChangeAsync(s.Made.LinkId, new ChangeLinkCommand(otherLogin, "all", null), CancellationToken.None);

        Assert.NotEqual(s.Made.RevisionId, swapped.RevisionId);
        Assert.Equal(pairBefore, await TextAsync("SELECT CredentialScopeName FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.Made.RevisionId)));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", job.JobId)));
        var tampering = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET CredentialScopeName = N'tampered' WHERE RevisionId = @R;", ("@R", s.Made.RevisionId)));
        Assert.True(tampering.Number >= 50000, "the immutability trigger refuses the change");
        Assert.Equal(pairBefore, await TextAsync("SELECT CredentialScopeName FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.Made.RevisionId)));
    }
}
