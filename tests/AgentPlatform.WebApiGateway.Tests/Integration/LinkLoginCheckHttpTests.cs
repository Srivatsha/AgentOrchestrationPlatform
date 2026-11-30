// File: LinkLoginCheckHttpTests.cs
// [DB] build-project-connections-b, slice L3 (owner-requested revision 2026-11-27: a project link's login must meet the same read-only rule as the connection's own login) over HTTP against the REAL
// Platform API host (real JWT validation, database personas, the real link service and SQL store, the shared audit component writing audit.AuditEvents). The Runner is not started: a test plays it
// with plain SQL. Proven here:
//   * who may call: no token 401; the check routes need connectors.publish (Author, Project Owner and Viewer are 403, no job);
//   * POST login-checks: 202 { jobId } with Cache-Control no-store, a job on the connection's Active revision naming the link revision, one Granted connectors.link-login.check-requested row with
//     the closed attributes and the job id (no vault path, no secret); GET returns { status, outcomeCode, message, checkedAt, verdict } and is never cached;
//   * refusals are Denied rows of the same type with their fixed code: JOB_OPEN, LINK_LOGIN_NOT_AVAILABLE, NOT_RELATIONAL, the hourly 429 (a Denied row only, no Granted row, no job), the
//     404 of a foreign or missing revision; a failing audit store is 503 and no job exists;
//   * the revision view's new members and the approval rule over HTTP: 409 WRITABLE_LOGIN_NOT_ALLOWED with the exact message and a Denied connectors.link.approved row (no Granted row), then 204
//     once read-only evidence exists.
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation for the one foreign-tenant test) through HeldTenants, lazily on the first call of HeldAsync and released in DisposeAsync:
// the login check limits (an hour's requests, one open job) are counted per tenant. Connection, project and definition rows carry "tst-" names, and audit rows are read from the time of the hold and by link id.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using AgentPlatform.PlatformApi;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Link login check routes and the approval rule, over HTTP.</summary>
public sealed class LinkLoginCheckHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IDisposable, IAsyncLifetime
{
    private HeldTenants? _held;

    /// <summary>Takes (once per test) the hold on Test Settings, and Test Isolation as the other tenant when asked; released in <see cref="DisposeAsync"/>.</summary>
    /// <param name="withOther">True to hold Test Isolation too (it must be asked for by the first call of the test).</param>
    /// <returns>The held tenants.</returns>
    /// <exception cref="InvalidOperationException">The test asked for the other tenant after it took the hold without it.</exception>
    private async Task<HeldTenants> HeldAsync(bool withOther = false)
    {
        _held ??= await HeldTenants.AcquireAsync(withOther);
        if (withOther && _held.Other is null)
        {
            throw new InvalidOperationException("The test took the hold without the other tenant first; ask for it in the first call.");
        }

        return _held;
    }

    /// <summary>Nothing to arrange before a test: the hold is taken by the first call of <see cref="HeldAsync"/>.</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Releases the hold the test took (the tenants are purged and reset), so a failing test still lets go of the locks.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync()
    {
        if (_held is not null)
        {
            await _held.DisposeAsync();
        }
    }

    private const string Links = "/api/v1/connection-links";
    private const string Message = "This project's login can change data. Ask your DBA for a read-only login, then check the login again.";
    private const string Server = "sql-lab.example.test";
    private const string Database = "Lab";
    private const string Manifest = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},"operations":[
         {"key":"read_orders","displayName":"Read Orders","description":"Reads rows of dbo.Orders (read-only).","kind":"readTable","objectKind":"table","object":{"schema":"dbo","name":"Orders"},"columns":[{"name":"OrderId","type":"int"}],"keyColumns":["OrderId"]},
         {"key":"vendor_by_id","displayName":"Vendor by id","description":"Finds one vendor.","kind":"approvedQuery","sql":"SELECT v.VendorId FROM dbo.Vendors v WHERE v.VendorId = @id","parameters":[{"name":"id","type":"integer","required":true}],"columns":[{"name":"VendorId","type":"int"}]}]}
        """;

    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over its own derived host.</summary>
    /// <param name="fixture">The real Platform API host.</param>
    public LinkLoginCheckHttpTests(PrincipalKindHttpTests.PlatformFactory fixture) => _factory = fixture.WithWebHostBuilder(builder => { });

    /// <summary>Disposes the derived host.</summary>
    public void Dispose() => _factory.Dispose();

    /// <summary>A tenant, a project with a Project Owner and an Author, a Relational connection with its own login, a link login (another pair) and a Pending request.</summary>
    private sealed record Seed(PersonaTenant Tenant, Guid Project, Guid Connection, Guid LinkRevision, Guid Link, string LinkScope, Guid Login);

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> TextAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync() is { } scalar && scalar is not DBNull ? Convert.ToString(scalar) : null;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static async Task<(HttpStatusCode Status, string Code)> CodeOfAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, body.RootElement.TryGetProperty("code", out var code) ? code.GetString()! : string.Empty);
    }

    private Task<List<AuditRow>> RowsAsync(Guid tenant, string like) => AuditRows.QueryAsync("TenantId = @t AND OccurredAtUtc >= @since AND EventType LIKE @l", ("@t", tenant), ("@l", like), ("@since", _held!.AuditSince));

    /// <summary>Creates the tenant, the SQL connection (Active, own login pair, details) and a Pending link request by the Project Owner.</summary>
    /// <param name="engine">Relational (default) or HttpApi.</param>
    /// <param name="inOtherTenant">True to seed the held Test Isolation tenant (the test must have asked for it in its first call of HeldAsync).</param>
    private async Task<Seed> SeedAsync(string engine = "Relational", bool inOtherTenant = false)
    {
        var t = inOtherTenant ? _held!.Other! : (await HeldAsync()).Tenant;
        var project = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", project), ("@T", t.TenantId), ("@N", "Finance " + project.ToString("N")[..6]), ("@U", t.Users["Admin"]));
        foreach (var (persona, role) in new[] { ("Project Owner", "Project Owner"), ("Author", "Author") })
        {
            await ExecAsync(
                "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
                ("@P", project), ("@U", t.Users[persona]), ("@T", t.TenantId), ("@R", role));
        }

        var relational = engine == "Relational";
        var (d, v, c, r) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var ownScope = "own" + Guid.NewGuid().ToString("N")[..10];
        var admin = t.Users["Admin"];
        var approver = t.Users["Approver"];
        var target = relational ? "Relational" : "HttpApi";
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, @P, N'Test definition', N'globe', @A);
              INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, 1, N'Draft', @M, @A);
              UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @B, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @B, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @A);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @Ty, @S, @A);",
            ("@D", d), ("@T", t.TenantId), ("@K", "d" + d.ToString("N")[..12]), ("@E", engine), ("@P", relational ? "SqlServer" : "generic"), ("@A", admin), ("@V", v),
            ("@M", relational ? Manifest : "{\"operations\":[{\"key\":\"op_a\",\"displayName\":\"A\",\"http\":{\"method\":\"GET\",\"path\":\"/a\"}}]}"), ("@B", approver),
            ("@H", new string('a', 64)), ("@C", c), ("@N", "conn-" + c.ToString("N")), ("@R", r), ("@Ty", target), ("@S", ownScope));
        if (relational)
        {
            await ExecAsync(
                "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, @S, 1433, @D, N'Mandatory');",
                ("@T", t.TenantId), ("@C", c), ("@R", r), ("@S", Server), ("@D", Database));
        }

        await ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;",
            ("@B", approver), ("@R", r), ("@C", c));
        var linkScope = "lnk" + Guid.NewGuid().ToString("N")[..10];
        var login = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CredentialKind) VALUES (@A, @T, NULL, @N, 5, @Ty, @S, @K);",
            ("@A", login), ("@T", t.TenantId), ("@N", "link login " + login.ToString("N")[..6]), ("@Ty", target), ("@S", linkScope), ("@K", relational ? "UsernamePassword" : null));
        using var owner = await t.ClientAsync(_factory, "Project Owner");
        using var created = await owner.PostAsJsonAsync(Links, new { connectionId = c, projectId = project, credentialAssetId = login, dataScope = "all", operations = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var made = await JsonOf(created);
        return new Seed(t, project, c, made.GetProperty("revisionId").GetGuid(), made.GetProperty("linkId").GetGuid(), linkScope, login);
    }

    /// <summary>Plays the Runner: a finished LinkLoginCheck job for the seed's revision (as the database owner).</summary>
    private static async Task<Guid> RecordCheckAsync(Seed s, string? warnings, string status = "Completed", string outcome = "OK", int requestedMinutesAgo = 0)
    {
        var job = Guid.NewGuid();
        var active = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", s.Connection)))!);
        await ExecAsync(
            "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId, RequestedAt) VALUES (@J, @T, @C, @A, @U, N'LinkLoginCheck', @L, DATEADD(MINUTE, -@M, SYSUTCDATETIME()));",
            ("@J", job), ("@T", s.Tenant.TenantId), ("@C", s.Connection), ("@A", active), ("@U", s.Tenant.Users["Approver"]), ("@L", s.LinkRevision), ("@M", requestedMinutesAgo));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'http-test' WHERE JobId = @J;", ("@J", job));
        await ExecAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = @S, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @C, WarningCodes = @W, ElapsedMs = 5, TestedTargetSha256 = @H WHERE JobId = @J;",
            ("@S", status), ("@C", outcome), ("@W", warnings), ("@H", WriteRightsTarget.Hash("Relational", s.LinkScope, Server, 1433, Database)), ("@J", job));
        return job;
    }

    private static async Task<long> JobsAsync(Seed s) =>
        Convert.ToInt64(await TextAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C AND JobKind = N'LinkLoginCheck';", ("@C", s.Connection)));

    // ------------------------------------------------------------------ who may call

    /// <summary>No token is 401; an Author, a Project Owner and a Viewer are 403 on both check routes and no job is created; an Approver is admitted.</summary>
    [Theory]
    [InlineData("Author")]
    [InlineData("Project Owner")]
    [InlineData("Viewer")]
    public async Task CheckRoutes_NeedPublish(string persona)
    {
        var s = await SeedAsync();
        using var anonymous = await s.Tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Links}/revisions/{s.LinkRevision}/login-checks/{Guid.NewGuid()}")).StatusCode);
        using var client = await s.Tenant.ClientAsync(_factory, persona);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Links}/revisions/{s.LinkRevision}/login-checks/{Guid.NewGuid()}")).StatusCode);

        Assert.Equal(0, await JobsAsync(s));
        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");
        Assert.Equal(HttpStatusCode.NotFound, (await approver.GetAsync($"{Links}/revisions/{s.LinkRevision}/login-checks/{Guid.NewGuid()}")).StatusCode);
    }

    // ------------------------------------------------------------------ request, read, audit

    /// <summary>202 { jobId } (no-store), the job on the Active revision naming the link revision, one Granted row with the closed attributes and the job id; GET returns the documented members and is never cached; a read-only result then shows as the verdict.</summary>
    [Fact]
    public async Task Request_Is202_AndAuditsTheClosedAttributes_AndGetReadsTheJob()
    {
        var s = await SeedAsync();
        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");

        using var response = await approver.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var body = await JsonOf(response);
        Assert.Equal(new[] { "jobId" }, Names(body));
        var job = body.GetProperty("jobId").GetGuid();
        Assert.Equal("LinkLoginCheck", await TextAsync("SELECT JobKind FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", job)));
        Assert.Equal(s.LinkRevision.ToString(), await TextAsync("SELECT CONVERT(NVARCHAR(40), LinkRevisionId) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", job)), ignoreCase: true);
        Assert.Equal(await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", s.Connection)),
            await TextAsync("SELECT CONVERT(NVARCHAR(40), RevisionId) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;", ("@J", job)), ignoreCase: true);

        var rows = await RowsAsync(s.Tenant.TenantId, "connectors.link-login.check-requested");
        var granted = Assert.Single(rows);
        Assert.Equal(("Granted", s.Project, s.Tenant.Users["Approver"]), (granted.Outcome, granted.ProjectId, granted.UserId));
        using var attributes = JsonDocument.Parse(granted.Attributes);
        var root = attributes.RootElement;
        Assert.Equal((job, s.LinkRevision, s.Link, s.Connection, s.Login), (root.GetProperty("jobId").GetGuid(), root.GetProperty("revisionId").GetGuid(), root.GetProperty("linkId").GetGuid(), root.GetProperty("connectionId").GetGuid(), root.GetProperty("assetId").GetGuid()));
        Assert.Equal(("Relational", s.LinkScope), (root.GetProperty("targetType").GetString(), root.GetProperty("scopeName").GetString()));

        using var open = await approver.GetAsync($"{Links}/revisions/{s.LinkRevision}/login-checks/{job}");
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Contains("no-store", open.Headers.CacheControl?.ToString());
        var openBody = await JsonOf(open);
        Assert.Equal(new[] { "checkedAt", "message", "outcomeCode", "status", "verdict" }, Names(openBody));
        Assert.Equal(("Pending", "none"), (openBody.GetProperty("status").GetString(), openBody.GetProperty("verdict").GetString()));

        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J;", ("@J", job));
        await ExecAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', WarningCodes = N'LOGIN_CAN_WRITE', TestedTargetSha256 = @H WHERE JobId = @J;",
            ("@J", job), ("@H", WriteRightsTarget.Hash("Relational", s.LinkScope, Server, 1433, Database)));
        var done = await JsonOf(await approver.GetAsync($"{Links}/revisions/{s.LinkRevision}/login-checks/{job}"));
        Assert.Equal(("Completed", "OK", "canWrite"), (done.GetProperty("status").GetString(), done.GetProperty("outcomeCode").GetString(), done.GetProperty("verdict").GetString()));
        Assert.Equal(JsonValueKind.String, done.GetProperty("checkedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, done.GetProperty("message").ValueKind);
        Assert.DoesNotContain("LOGIN_CAN_WRITE", done.ToString(), StringComparison.Ordinal); // raw warning codes are never returned, only the verdict
    }

    /// <summary>Every refusal is a Denied row of the same type with its fixed code and no job: JOB_OPEN, NOT_RELATIONAL, LINK_LOGIN_NOT_AVAILABLE, and the one 404 of a foreign or missing revision.</summary>
    [Fact]
    public async Task EveryRefusal_IsADeniedRow_WithItsFixedCode()
    {
        await HeldAsync(withOther: true);
        var s = await SeedAsync();
        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");
        Assert.Equal(HttpStatusCode.Accepted, (await approver.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null)).StatusCode);

        Assert.Equal((HttpStatusCode.Conflict, "JOB_OPEN"), await CodeOfAsync(await approver.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null)));
        Assert.Equal((HttpStatusCode.NotFound, "LINK_TARGET_NOT_FOUND"), await CodeOfAsync(await approver.PostAsync($"{Links}/revisions/{Guid.NewGuid()}/login-checks", null)));

        var http = await SeedAsync("HttpApi", inOtherTenant: true);
        using var httpApprover = await http.Tenant.ClientAsync(_factory, "Approver");
        Assert.Equal((HttpStatusCode.Conflict, "NOT_RELATIONAL"), await CodeOfAsync(await httpApprover.PostAsync($"{Links}/revisions/{http.LinkRevision}/login-checks", null)));
        Assert.Equal((HttpStatusCode.NotFound, "LINK_TARGET_NOT_FOUND"), await CodeOfAsync(await httpApprover.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null)));

        var removed = await SeedAsync();
        using var removedApprover = await removed.Tenant.ClientAsync(_factory, "Approver");
        using var owner = await removed.Tenant.ClientAsync(_factory, "Project Owner");
        (await owner.DeleteAsync($"{Links}/{removed.Link}")).EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode.Conflict, "LINK_LOGIN_NOT_AVAILABLE"), await CodeOfAsync(await removedApprover.PostAsync($"{Links}/revisions/{removed.LinkRevision}/login-checks", null)));
        Assert.Equal(0, await JobsAsync(removed));
        Assert.Equal(0, await JobsAsync(http));
        Assert.Equal(1, await JobsAsync(s));

        var denied = (await RowsAsync(s.Tenant.TenantId, "connectors.link-login.check-requested")).Where(r => r.Outcome == "Denied").Select(r => r.ReasonCode).ToArray();
        Assert.Contains("JOB_OPEN", denied);
        Assert.Contains("LINK_TARGET_NOT_FOUND", denied);
        var removedDenied = (await RowsAsync(removed.Tenant.TenantId, "connectors.link-login.check-requested")).Single(r => r.Outcome == "Denied" && r.Attributes.Contains(removed.Link.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal("LINK_LOGIN_NOT_AVAILABLE", removedDenied.ReasonCode);
        Assert.Equal(removed.Link, JsonDocument.Parse(removedDenied.Attributes).RootElement.GetProperty("linkId").GetGuid());
    }

    /// <summary>The hourly limit is 429 LINK_LOGIN_CHECK_RATE_LIMITED with ONLY a Denied row (no Granted row) and no job.</summary>
    [Fact]
    public async Task HourlyLimit_Is429_WithOnlyADeniedRow()
    {
        var s = await SeedAsync();
        for (var i = 0; i < 20; i++)
        {
            await RecordCheckAsync(s, null, requestedMinutesAgo: 10);
        }

        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");
        using var response = await approver.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null);

        Assert.Equal((HttpStatusCode.TooManyRequests, "LINK_LOGIN_CHECK_RATE_LIMITED"), await CodeOfAsync(response));
        var rows = await RowsAsync(s.Tenant.TenantId, "connectors.link-login.check-requested");
        var only = Assert.Single(rows);
        Assert.Equal(("Denied", "LINK_LOGIN_CHECK_RATE_LIMITED"), (only.Outcome, only.ReasonCode));
        Assert.Equal(20, await JobsAsync(s));
    }

    /// <summary>When the REQUIRED audit write fails the answer is 503 and no job exists.</summary>
    [Fact]
    public async Task WhenTheRequiredAuditWriteFails_Is503_AndNoJobIsCreated()
    {
        var s = await SeedAsync();
        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(
                ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), new[] { "connectors.link-login.check-requested" }, grantedOnly: true)))));
        using var approver = await s.Tenant.ClientAsync(failing, "Approver");

        using var response = await approver.PostAsync($"{Links}/revisions/{s.LinkRevision}/login-checks", null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, await JobsAsync(s));
    }

    // ------------------------------------------------------------------ the view and the approval rule

    /// <summary>The revision view carries loginCheck { verdict, checkedAt, jobOpen, canCheck, cannotCheckCode } and approvalBlocked, approvalBlockedCode, approvalBlockedMessage; they follow the evidence.</summary>
    [Fact]
    public async Task View_CarriesTheEvidenceMembers()
    {
        var s = await SeedAsync();
        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");

        var before = await JsonOf(await approver.GetAsync($"{Links}/revisions/{s.LinkRevision}"));
        Assert.Contains("loginCheck", Names(before));
        Assert.Equal(new[] { "canCheck", "cannotCheckCode", "checkedAt", "jobOpen", "verdict" }, Names(before.GetProperty("loginCheck")));
        Assert.Equal(("notChecked", true, true, "WRITABLE_LOGIN_NOT_ALLOWED", Message), (before.GetProperty("loginCheck").GetProperty("verdict").GetString(), before.GetProperty("loginCheck").GetProperty("canCheck").GetBoolean(),
            before.GetProperty("approvalBlocked").GetBoolean(), before.GetProperty("approvalBlockedCode").GetString(), before.GetProperty("approvalBlockedMessage").GetString()));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("loginCheck").GetProperty("checkedAt").ValueKind);

        await RecordCheckAsync(s, null);
        var after = await JsonOf(await approver.GetAsync($"{Links}/revisions/{s.LinkRevision}"));
        Assert.Equal(("readOnly", false, JsonValueKind.Null, JsonValueKind.Null), (after.GetProperty("loginCheck").GetProperty("verdict").GetString(), after.GetProperty("approvalBlocked").GetBoolean(),
            after.GetProperty("approvalBlockedCode").ValueKind, after.GetProperty("approvalBlockedMessage").ValueKind));
        Assert.Equal(JsonValueKind.String, after.GetProperty("loginCheck").GetProperty("checkedAt").ValueKind);
    }

    /// <summary>Approve is 409 WRITABLE_LOGIN_NOT_ALLOWED with the exact message for no evidence and for a can-write check: a Denied connectors.link.approved row with the code and NO Granted row; the revision stays Pending. A read-only check then lets the approval through (204, Granted row).</summary>
    [Fact]
    public async Task Approve_IsRefusedWithoutReadOnlyEvidence_AndAllowedWith()
    {
        var s = await SeedAsync();
        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");

        using var noEvidence = await approver.PostAsJsonAsync($"{Links}/revisions/{s.LinkRevision}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, noEvidence.StatusCode);
        var body = await JsonOf(noEvidence);
        Assert.Equal(("WRITABLE_LOGIN_NOT_ALLOWED", Message), (body.GetProperty("code").GetString(), body.GetProperty("detail").GetString()));

        await RecordCheckAsync(s, "LOGIN_CAN_WRITE,LOGIN_CAN_ALTER");
        Assert.Equal((HttpStatusCode.Conflict, "WRITABLE_LOGIN_NOT_ALLOWED"), await CodeOfAsync(await approver.PostAsJsonAsync($"{Links}/revisions/{s.LinkRevision}/approve", new { })));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", s.LinkRevision)));
        var rows = await RowsAsync(s.Tenant.TenantId, "connectors.link.approved");
        Assert.DoesNotContain(rows, r => r.Outcome == "Granted");
        Assert.Equal(2, rows.Count(r => r is { Outcome: "Denied", ReasonCode: "WRITABLE_LOGIN_NOT_ALLOWED" }));

        await RecordCheckAsync(s, null);
        using var approved = await approver.PostAsJsonAsync($"{Links}/revisions/{s.LinkRevision}/approve", new { });
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        Assert.Contains(await RowsAsync(s.Tenant.TenantId, "connectors.link.approved"), r => r.Outcome == "Granted");
    }

    /// <summary>A connection of another engine is unaffected: the view says not blocked and the approval is 204 as before.</summary>
    [Fact]
    public async Task HttpConnection_IsUnaffected()
    {
        var s = await SeedAsync("HttpApi");
        using var approver = await s.Tenant.ClientAsync(_factory, "Approver");

        var view = await JsonOf(await approver.GetAsync($"{Links}/revisions/{s.LinkRevision}"));
        Assert.Equal((false, "NOT_RELATIONAL"), (view.GetProperty("approvalBlocked").GetBoolean(), view.GetProperty("loginCheck").GetProperty("cannotCheckCode").GetString()));

        using var approved = await approver.PostAsJsonAsync($"{Links}/revisions/{s.LinkRevision}/approve", new { });
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
    }
}
