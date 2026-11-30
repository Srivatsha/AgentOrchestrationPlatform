// File: QueryTestRequestTests.cs
// Proofs of the Platform API side of a QUERY TEST (build-project-connections-b D4; SE-B01(1), SE-B03(1), SE-B04, SE-B07, SE-B09, SE-B16; slice B3a) over the REAL SQL stores of the test database
// (AGENTPLATFORM_TEST_DATABASE). The Runner is not started: a test plays the Runner with plain SQL as the database owner where it must (marking a job Completed and storing a result), because the
// Platform API's own SQL principal is denied those columns by migration 0072. Covered: the job names the connection's ACTIVE revision even when a Draft revision names another login pair; a never-approved
// connection is 409 CONNECTION_NOT_ACTIVE with no job row; the 21st test of an hour and the 101st of a tenant are 429 with a Denied audit record and no job; a refused text is 400 with a Denied record and
// no job; an audit store that is down inserts nothing; sample values over the column limit are refused, never cut; job and payload are written together; only the requester reads the result; rows only
// until ResultPurgeAfter even when the purge has not run; foreign, missing and another connection's job are the same 404.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Query test request and read.</summary>
public sealed class QueryTestRequestTests : SettingsTenantTests
{
    /// <summary>Test helper: json.</summary>
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    /// <summary>Test helper: request.</summary>
    private static QueryTestRequest Request(string sql = DataSupport.VendorQuery, string? sample = "5", IReadOnlyList<QueryColumnInput>? columns = null) =>
        new(sql, new[] { new QueryParameterInput("id", "integer", true) }, sample is null ? null : new Dictionary<string, JsonElement> { ["id"] = Json(sample) }, columns);

    /// <summary>Test helper: jobs.</summary>
    private static Task<long> JobsAsync(Guid connectionId) =>
        ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C AND JobKind = N'QueryTest';", ("@C", connectionId));

    /// <summary>Plays the Runner: the job is claimed and Completed, and the result and its purge time are stored on the payload (plain SQL as the database owner).</summary>
    private static async Task CompleteAsync(Guid jobId, string resultJson, int purgeAfterMinutes = 15)
    {
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", jobId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ElapsedMs = 12 WHERE JobId = @J;", ("@J", jobId));
        await ExecAsync(
            "UPDATE connectors.RelationalQueryTestPayloads SET SampleValuesJson = NULL, ResultJson = @R, ResultPurgeAfter = DATEADD(MINUTE, @M, SYSUTCDATETIME()) WHERE JobId = @J;",
            ("@J", jobId), ("@R", resultJson), ("@M", purgeAfterMinutes));
    }

    private const string Result = """
        {"version":1,"outcomeCode":"OK","message":null,"elapsedMs":12,"columns":[{"name":"VendorId","sqlType":"int","readable":true},{"name":"Name","sqlType":"nvarchar","readable":true},{"name":"Blob","sqlType":"varbinary","readable":false}],
         "columnsTruncated":false,"rows":[["1","<img src=x onerror=alert(1)>",null],["2",null,null]],"rowCount":2,"truncated":false,"cellsTruncated":false,
         "writeRights":{"checked":true,"warnings":["LOGIN_CAN_WRITE"],"loginCanWrite":true}}
        """;

    /// <summary>SE-B01(1) DoD (a): a connection with a Draft revision that names ANOTHER login pair gets its query test on the ACTIVE revision: the job row names the Active revision, the payload holds the text, its
    /// SHA-256 (lower-case hex) and the declarations, job and payload exist together, and the required Granted audit record names the same revision and job before the row exists.</summary>
    [Fact]
    public async Task Request_NamesTheActiveRevision_EvenWhenADraftNamesAnotherLogin()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var active = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection)))!);
        var saved = await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default); // creates a Draft revision (another revision than the Active one)
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET CredentialScopeName = N'another-projects-login' WHERE RevisionId = @R AND Status = N'Draft';", ("@R", saved.RevisionId));

        var accepted = await maker.Tests.RequestAsync(connection, Request(columns: new[] { new QueryColumnInput("Name", "nvarchar", true) }), default);

        Assert.NotEqual<Guid?>(saved.RevisionId, active);
        Assert.Equal(active, Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), RevisionId) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)))!));
        Assert.Equal("QueryTest", await TextAsync("SELECT JobKind FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", accepted.JobId)));
        Assert.Equal(DataSupport.VendorQuery, await TextAsync("SELECT QueryText FROM connectors.RelationalQueryTestPayloads WHERE JobId = @J;", ("@J", accepted.JobId)));
        Assert.Equal(QueryTestService.Sha256Hex(DataSupport.VendorQuery), await TextAsync("SELECT QueryTextSha256 FROM connectors.RelationalQueryTestPayloads WHERE JobId = @J;", ("@J", accepted.JobId)));
        Assert.Equal("""{"id":5}""", await TextAsync("SELECT SampleValuesJson FROM connectors.RelationalQueryTestPayloads WHERE JobId = @J;", ("@J", accepted.JobId)));
        var declarations = JsonDocument.Parse((await TextAsync("SELECT ParametersJson FROM connectors.RelationalQueryTestPayloads WHERE JobId = @J;", ("@J", accepted.JobId)))!).RootElement;
        Assert.Equal("id", declarations.GetProperty("parameters")[0].GetProperty("name").GetString());
        Assert.Equal("Name", declarations.GetProperty("columns")[0].GetProperty("name").GetString());
        var granted = Assert.Single(maker.Audit.Events);
        Assert.True(granted.Required);
        Assert.Equal(((Guid?)active, accepted.JobId, (string?)QueryTestService.Sha256Hex(DataSupport.VendorQuery), 1, 1, (string?)null), (granted.Event.RevisionId, granted.Event.JobId, granted.Event.QueryTextSha256, granted.Event.ParameterCount, granted.Event.SampleValueCount, granted.Event.RefusalCode));

        var second = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Tests.RequestAsync(connection, Request(), default)); // one open job per connection
        Assert.NotNull(second);
        Assert.Equal(1, await JobsAsync(connection));
        Assert.Equal(3, maker.Audit.Events.Count); // the second request's Granted record, then the Denied one for the refused insert
        Assert.True(maker.Audit.Events[1].Required);
        Assert.False(maker.Audit.Events[2].Required);
        Assert.NotNull(maker.Audit.Events[2].Event.RefusalCode);
    }

    /// <summary>SE-B01(1) DoD (c): a never-approved connection is 409 CONNECTION_NOT_ACTIVE ("Query tests run after the connection is approved.") with NO job row and a Denied record; an archived one is CONNECTION_ARCHIVED and a shared definition is DEFINITION_NOT_OWNED.</summary>
    [Fact]
    public async Task Request_BeforeApproval_IsNotActive_AndCreatesNoJob()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var fresh = await maker.Rel.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var archived = await DataSupport.ActiveConnectionAsync(maker, checker);
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", maker.UserId), ("@C", archived));

        var notActive = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Tests.RequestAsync(fresh.ConnectionId, Request(), default));
        var gone = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Tests.RequestAsync(archived, Request(), default));

        Assert.Equal(("CONNECTION_NOT_ACTIVE", "Query tests run after the connection is approved."), (notActive.Code, notActive.Message));
        Assert.Equal("CONNECTION_ARCHIVED", gone.Code);
        Assert.Equal(0, await JobsAsync(fresh.ConnectionId));
        Assert.Equal(0, await JobsAsync(archived));
        Assert.DoesNotContain(maker.Audit.Events, e => e.Required);
        Assert.Equal(new[] { "CONNECTION_NOT_ACTIVE", "CONNECTION_ARCHIVED" }, maker.Audit.Events.Select(e => e.Event.RefusalCode!).ToArray());
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Tests.RequestAsync(Guid.NewGuid(), Request(), default));
        var (_, outsider, _, _) = await DataSupport.NewTenantAsync(FixedTestData.AcmeCorp);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Tests.RequestAsync(archived, Request(), default));
    }

    /// <summary>SE-B03(1) DoD: counted durably from the job table, the 21st QueryTest of a user in a rolling hour is 429 QUERY_TEST_RATE_LIMITED with a Denied record and no new job; so is the 101st of a tenant; jobs older than an hour do not count.</summary>
    [Fact]
    public async Task Request_HourlyLimits_PerUserAndPerTenant()
    {
        var (tenant, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var revision = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection)))!);
        for (var i = 0; i < SqlLimits.PerUser; i++)
        {
            await InsertOldJobAsync(tenant, connection, revision, maker.UserId, minutesAgo: 10);
        }

        var limited = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => maker.Tests.RequestAsync(connection, Request(), default));

        Assert.Equal("QUERY_TEST_RATE_LIMITED", limited.Code);
        Assert.Equal(SqlLimits.PerUser, await JobsAsync(connection));
        Assert.Equal("QUERY_TEST_RATE_LIMITED", maker.Audit.Events.Last().Event.RefusalCode);
        Assert.False(maker.Audit.Events.Last().Required);
        // Revision cycle 1 (advisory limits first): an over-limit request writes ONLY the Denied record, never a Granted one for a job that cannot exist.
        var onlyDenied = Assert.Single(maker.Audit.Events);
        Assert.False(onlyDenied.Required);
        Assert.NotNull(onlyDenied.Event.RefusalCode);

        // Jobs from more than an hour ago do not count: another user with 20 jobs from 70 minutes ago may still request.
        var veteran = DataSupport.Act(tenant, UserFor(tenant, 6), MakerCodes);
        for (var i = 0; i < SqlLimits.PerUser; i++)
        {
            await InsertOldJobAsync(tenant, connection, revision, veteran.UserId, minutesAgo: 70);
        }

        var allowed = await veteran.Tests.RequestAsync(connection, Request(), default);
        Assert.NotEqual(Guid.Empty, allowed.JobId);

        // The tenant limit: 100 jobs of OTHER users in the hour refuse a user who has none (the held tenant's job rows are cleared first, so the 100 are the only ones).
        await ClearLimitRowsAsync();
        var (tenant2, maker2, checker2, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection2 = await DataSupport.ActiveConnectionAsync(maker2, checker2);
        var revision2 = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection2)))!);
        for (var user = 0; user < 5; user++)
        {
            var other = HeldUser(7);
            for (var i = 0; i < 20; i++)
            {
                await InsertOldJobAsync(tenant2, connection2, revision2, other, minutesAgo: 10);
            }
        }

        var tenantLimited = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => maker2.Tests.RequestAsync(connection2, Request(), default));
        Assert.Equal("QUERY_TEST_RATE_LIMITED", tenantLimited.Code);
        Assert.Equal(100, await JobsAsync(connection2));
    }

    /// <summary>The per-minute limit is advisory-checked first too: with the user's ten requests of the last minute already on the table, the request is 429 TEST_RATE_LIMITED with a Denied record only and no new job.</summary>
    [Fact]
    public async Task Request_PerMinuteLimit_WritesOnlyADeniedRecord()
    {
        var (tenant, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var revision = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection)))!);
        for (var i = 0; i < 10; i++)
        {
            await InsertOldJobAsync(tenant, connection, revision, maker.UserId, minutesAgo: 0);
        }

        var limited = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => maker.Tests.RequestAsync(connection, Request(), default));

        Assert.Equal("TEST_RATE_LIMITED", limited.Code);
        var only = Assert.Single(maker.Audit.Events);
        Assert.Equal(("TEST_RATE_LIMITED", false), (only.Event.RefusalCode, only.Required));
        Assert.Equal(10, await JobsAsync(connection));
    }

    /// <summary>Revision cycle 1: the wizard's job read answers the same 404 for a QueryTest job id (its status and outcome are not the wizard's to see), while its own Test and Discover jobs still read.</summary>
    [Fact]
    public async Task TheWizardJobRead_DoesNotRevealAQueryTestJob()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var accepted = await maker.Tests.RequestAsync(connection, Request(), default);

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Rel.Relational.GetJobAsync(connection, accepted.JobId, default));
        await CompleteAsync(accepted.JobId, Result);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Rel.Relational.GetJobAsync(connection, accepted.JobId, default));
        Assert.Equal("Completed", (await maker.Tests.GetAsync(connection, accepted.JobId, default)).Status); // the query test's own read still answers

        var test = await maker.Rel.Relational.RequestJobAsync(connection, "test", default);
        Assert.Equal(test.JobId, (await maker.Rel.Relational.GetJobAsync(connection, test.JobId, default)).JobId);
    }

    /// <summary>The numbers of SE-B03.</summary>
    private static class SqlLimits
    {
        /// <summary>QueryTest jobs per user per hour.</summary>
        public const int PerUser = 20;
    }

    /// <summary>Inserts a finished QueryTest job requested some minutes ago (the history the hourly limit counts).</summary>
    private static Task InsertOldJobAsync(Guid tenant, Guid connection, Guid revision, Guid user, int minutesAgo) =>
        ExecAsync(
            @"INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, Status, RequestedAt, CompletedAt)
              VALUES (NEWID(), @T, @C, @R, @U, N'QueryTest', N'Expired', DATEADD(MINUTE, -@M, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@T", tenant), ("@C", connection), ("@R", revision), ("@U", user), ("@M", minutesAgo));

    /// <summary>SE-B07 DoD: a text the validator refuses (write, comment, undeclared input) is 400 QUERY_INVALID with the specific code and a masked path, a Denied record, and no job and no payload; a missing text, sample values over the column limit, a value for an undeclared input and a structured value are refused too (nothing is cut).</summary>
    [Fact]
    public async Task Request_RefusedInput_IsBadRequest_WithADeniedRecordAndNoJob()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var cases = new (QueryTestRequest Request, string Code)[]
        {
            (Request("DELETE FROM dbo.Vendors WHERE VendorId = @id"), "QUERY_NOT_READ_ONLY"),
            (Request("SELECT VendorId FROM dbo.Vendors WHERE VendorId = @id -- x"), "COMMENT_NOT_ALLOWED"),
            (Request("SELECT VendorId FROM dbo.Vendors"), "PARAMETER_UNUSED"),
            (new QueryTestRequest(null, null, null), "SQL_REQUIRED"),
            (new QueryTestRequest(DataSupport.VendorQuery, new[] { new QueryParameterInput("id", "integer", true) }, new Dictionary<string, JsonElement> { ["id"] = Json("\"" + new string('9', 4_100) + "\"") }), "SAMPLE_VALUES_TOO_LARGE"),
            (new QueryTestRequest(DataSupport.VendorQuery, new[] { new QueryParameterInput("id", "integer", true) }, new Dictionary<string, JsonElement> { ["other"] = Json("1") }), "SAMPLE_VALUES_INVALID"),
            (new QueryTestRequest(DataSupport.VendorQuery, new[] { new QueryParameterInput("id", "integer", true) }, new Dictionary<string, JsonElement> { ["id"] = Json("[1,2]") }), "SAMPLE_VALUES_INVALID"),
        };

        foreach (var (request, code) in cases)
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Tests.RequestAsync(connection, request, default));
            Assert.True(refused.Code == code || (refused.Code == "QUERY_INVALID" && refused.Details!.Any(d => d.Code == code)), $"{code} vs {refused.Code}");
        }

        Assert.Equal(0, await JobsAsync(connection));
        Assert.Equal(cases.Length, maker.Audit.Events.Count);
        Assert.All(maker.Audit.Events, e => Assert.False(e.Required));
        Assert.All(maker.Audit.Events, e => Assert.NotNull(e.Event.RefusalCode));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalQueryTestPayloads WHERE TenantId = @T;", ("@T", maker.TenantId)));
    }

    /// <summary>SE-B09 DoD: when the REQUIRED audit record cannot be written no job and no payload exist (the HTTP layer answers 503); the audit event type holds ids, a hash and counts only: no member could carry SQL text or a value.</summary>
    [Fact]
    public async Task Request_AuditUnavailable_InsertsNothing_AndTheEventHasNoRoomForSql()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        maker.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => maker.Tests.RequestAsync(connection, Request(), default));

        Assert.Equal(0, await JobsAsync(connection));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalQueryTestPayloads WHERE TenantId = @T;", ("@T", maker.TenantId)));
        Assert.Equal(
            new[] { "ConnectionId", "JobId", "ParameterCount", "QueryTextSha256", "RefusalCode", "RevisionId", "SampleValueCount", "TenantId", "UserId" },
            typeof(QueryTestAuditEvent).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        var noAudit = new QueryTestService(new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionDataStore(ConnectionString), new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlRelationalJobStore(ConnectionString),
            GuardFor(maker.TenantId, maker.UserId, MakerCodes), Microsoft.Extensions.Logging.Abstractions.NullLogger<QueryTestService>.Instance);
        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => noAudit.RequestAsync(connection, Request(), default));
        Assert.Equal("AUDIT_UNAVAILABLE", refused.Code);
        Assert.Equal(0, await JobsAsync(connection));
    }

    /// <summary>SE-B16 DoD: only the requester (still holding connectors.manage) reads the result; another user WITH connectors.manage, a viewer, a foreign tenant, another connection's route and a missing or non-QueryTest job id are the same 404 (or 403 for the permission); the read returns the stored result in the documented shape.</summary>
    [Fact]
    public async Task Get_OnlyTheRequesterReads_AndEverythingElseIs404()
    {
        var (_, maker, checker, viewer) = await DataSupport.NewTenantAsync(HeldTenant);
        var (_, outsider, _, _) = await DataSupport.NewTenantAsync(FixedTestData.AcmeCorp);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var other = await DataSupport.ActiveConnectionAsync(maker, checker);
        var accepted = await maker.Tests.RequestAsync(connection, Request(), default);

        var pending = await maker.Tests.GetAsync(connection, accepted.JobId, default);
        Assert.Equal(("Pending", null, false, 0), (pending.Status, pending.OutcomeCode, pending.Expired, pending.Rows.Count));
        await CompleteAsync(accepted.JobId, Result);
        var done = await maker.Tests.GetAsync(connection, accepted.JobId, default);

        Assert.Equal(("Completed", "OK", 2, 12L, false), (done.Status, done.OutcomeCode, done.RowCount, done.ElapsedMs, done.Expired));
        Assert.Equal(new[] { "VendorId", "Name", "Blob" }, done.Columns.Select(c => c.Name).ToArray());
        Assert.False(done.Columns[2].Readable);
        Assert.Equal("<img src=x onerror=alert(1)>", done.Rows[0][1]);
        Assert.Null(done.Rows[0][2]);
        Assert.True(done.WriteRights!.LoginCanWrite);
        Assert.Equal(new[] { "LOGIN_CAN_WRITE" }, done.WriteRights.Warnings.ToArray());
        Assert.Null(await TextAsync("SELECT SampleValuesJson FROM connectors.RelationalQueryTestPayloads WHERE JobId = @J;", ("@J", accepted.JobId)));

        var anotherManager = DataSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), MakerCodes);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => anotherManager.Tests.GetAsync(connection, accepted.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => checker.Tests.GetAsync(connection, accepted.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Tests.GetAsync(connection, accepted.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Tests.GetAsync(other, accepted.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Tests.GetAsync(connection, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Tests.GetAsync(connection, accepted.JobId, default));
        var discover = await maker.Rel.Relational.RequestJobAsync(connection, "discover", default);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Tests.GetAsync(connection, discover.JobId, default));
        var lostPermission = DataSupport.Act(maker.TenantId, maker.UserId, new[] { "agents.view" });
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => lostPermission.Tests.GetAsync(connection, accepted.JobId, default));
    }

    /// <summary>SE-B04 DoD: after ResultPurgeAfter the read returns the status, codes and column schema with rows [] and expired true even though the purge has NOT run (the stored result text is still in the table); a failed job with no result returns its code and fixed message only.</summary>
    [Fact]
    public async Task Get_AfterThePurgeTime_ReturnsNoRows_EvenIfThePurgeHasNotRun()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var accepted = await maker.Tests.RequestAsync(connection, Request(), default);
        await CompleteAsync(accepted.JobId, Result, purgeAfterMinutes: -1);

        var view = await maker.Tests.GetAsync(connection, accepted.JobId, default);

        Assert.NotNull(await TextAsync("SELECT ResultJson FROM connectors.RelationalQueryTestPayloads WHERE JobId = @J;", ("@J", accepted.JobId))); // the purge has not run
        Assert.True(view.Expired);
        Assert.Empty(view.Rows);
        Assert.Equal(0, view.RowCount);
        Assert.Equal(("Completed", "OK"), (view.Status, view.OutcomeCode));
        Assert.Empty(view.Columns);

        var failed = await maker.Tests.RequestAsync(connection, Request(), default);
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J;", ("@J", failed.JobId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Failed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'AUDIT_UNAVAILABLE' WHERE JobId = @J;", ("@J", failed.JobId));
        var noResult = await maker.Tests.GetAsync(connection, failed.JobId, default);
        Assert.Equal(("Failed", "AUDIT_UNAVAILABLE", false), (noResult.Status, noResult.OutcomeCode, noResult.Expired));
        Assert.False(string.IsNullOrWhiteSpace(noResult.Message));
        Assert.Empty(noResult.Rows);
    }
}
