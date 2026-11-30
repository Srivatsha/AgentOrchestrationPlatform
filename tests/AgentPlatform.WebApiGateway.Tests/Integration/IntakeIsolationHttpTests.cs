// File: IntakeIsolationHttpTests.cs
// QA-H2 on the REAL host (build-email-intake review cycle 1): tenant and project isolation of all twelve intake and mailbox routes, with rows seeded in tenant A,
// project P (an intake, a mailbox connection with an Active and a Draft revision and details, a mailbox job):
//   * tenant B's Admin calling with A's REAL ids, and A's Admin calling with RANDOM ids, get the same 404 body on every route (no oracle for another tenant's ids or
//     for a project that does not exist: before the fix a tenant Admin got 200 [] for a random project);
//   * an A user who is not a member of P (a Viewer) gets the same 404 on the three project-scoped read routes; the write routes need intake.manage (Admin only, and a
//     tenant Admin reaches every project), so a non-member is refused 403 by the route policy, identically for real and random ids. The four mailbox connection routes
//     are tenant-level (a connection belongs to no project), so a same-tenant user with the permission legitimately reaches them;
//   * an A caller who may act (the Admin, and a member of P for the reads) gets 200 / 201 / 202 / 204;
//   * creating an intake with tenant B's mailbox connection id is 400 CONNECTION_INVALID.
// Queue step 16: every test holds the fixed Test Settings tenant (tenant A) and Test Isolation (tenant B) through HeldTenants (InitializeAsync and DisposeAsync): the tests count tenant A's intakes
// and seed a mailbox connection, a link and a job in each tenant. Connection, definition, queue and intake names carry the "tst-" prefix (an active connection is immutable and stays behind).

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>QA-H2: same 404 for foreign tenant, non-member and random ids on the intake routes.</summary>
public sealed class IntakeIsolationHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _a = null!;
    private PersonaTenant _b = null!;
    private Seeded _seed = null!;
    private Seeded _foreign = null!;

    /// <summary>Creates the class.</summary>
    /// <param name="factory">The shared host.</param>
    public IntakeIsolationHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _a = _held.Tenant;
        _b = _held.Other!;
        _seed = await SeedAsync(_a);
        _foreign = await SeedAsync(_b);
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, TenantId) SELECT @P, @U, RoleId, @T FROM tenancy.Roles WHERE Name = N'Author';", ("@P", _seed.ProjectId), ("@U", _a.Users["Author"]), ("@T", _a.TenantId));
    }

    /// <summary>Stops the intakes the tests left running (a poller must not read the fake mailbox), then releases the held tenants (the intakes are deleted and both tenants are reset).</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync()
    {
        try
        {
            await ExecAsync("UPDATE intake.Intakes SET Status = N'Stopped', PausedReason = NULL WHERE TenantId IN (@A, @B);", ("@A", _a.TenantId), ("@B", _b.TenantId));
        }
        finally
        {
            await _held.DisposeAsync();
        }
    }

    /// <summary>QA-H2: every route, the foreign tenant's Admin with A's real ids, A's Admin with random ids and (reads) a non-member: the same 404 body; a caller who may act
    /// gets the success status.</summary>
    [Fact]
    public async Task EveryRoute_ForeignTenantAndNonMember_SameAsMissing()
    {
        using var foreignAdmin = await _b.ClientAsync(_factory, "Admin");
        using var admin = await _a.ClientAsync(_factory, "Admin");
        using var nonMember = await _a.ClientAsync(_factory, "Viewer");
        using var member = await _a.ClientAsync(_factory, "Author");
        var notFound = new HashSet<string>();

        foreach (var route in Routes(_seed))
        {
            var foreign = await SendAsync(foreignAdmin, route);
            Assert.True(foreign.Status == HttpStatusCode.NotFound, $"{route.Method} {route.Path} as the foreign Admin: {foreign.Status}");
            notFound.Add(foreign.Body);

            var random = await SendAsync(admin, route with { Path = Randomise(route.Path) });
            Assert.True(random.Status == HttpStatusCode.NotFound, $"{route.Method} {route.Path} with random ids: {random.Status}");
            notFound.Add(random.Body);
        }

        foreach (var route in Routes(_seed).Where(r => r.ProjectScoped))
        {
            var outsider = await SendAsync(nonMember, route);
            if (route.Method == "GET")
            {
                Assert.True(outsider.Status == HttpStatusCode.NotFound, $"{route.Method} {route.Path} as a non-member: {outsider.Status}");
                notFound.Add(outsider.Body);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Forbidden, outsider.Status);
                Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nonMember, route with { Path = Randomise(route.Path) })).Status);
            }
        }

        Assert.Single(notFound);

        foreach (var route in Routes(_seed).Where(r => r.ProjectScoped && r.Method == "GET"))
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(member, route)).Status);
        }

        foreach (var route in Routes(_seed))
        {
            var result = await SendAsync(admin, route);
            Assert.True(result.Status == route.Success, $"{route.Method} {route.Path} as A's Admin: {result.Status} {result.Body}");
        }
    }

    /// <summary>QA-H2: tenant B's mailbox connection id in a create of tenant A is 400 CONNECTION_INVALID (and creates nothing).</summary>
    [Fact]
    public async Task Create_ForeignTenantConnection_ConnectionInvalid()
    {
        using var admin = await _a.ClientAsync(_factory, "Admin");
        var response = await admin.PostAsJsonAsync($"/api/v1/projects/{_seed.ProjectId}/intakes", Body(_foreign.ConnectionId, _seed.QueueId, "foreign-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains(problem.RootElement.GetProperty("errors").GetProperty("connectionId").EnumerateArray(), e => e.GetString() == "CONNECTION_INVALID");
        Assert.Equal(2L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM intake.Intakes WHERE TenantId = @T;", ("@T", _a.TenantId)));
    }

    /// <summary>One route call.</summary>
    private sealed record Route(string Method, string Path, object? Body, HttpStatusCode Success, bool ProjectScoped);

    /// <summary>The twelve routes in an order that lets every success call succeed (update before start, stop after start, delete a freshly created intake).</summary>
    private static IEnumerable<Route> Routes(Seeded s)
    {
        var p = s.ProjectId;
        var i = s.IntakeId;
        yield return new Route("GET", $"/api/v1/projects/{p}/intakes", null, HttpStatusCode.OK, true);
        yield return new Route("POST", $"/api/v1/projects/{p}/intakes", Body(s.ConnectionId, s.QueueId, "tst-iso-" + Guid.NewGuid().ToString("N")[..8]), HttpStatusCode.Created, true);
        yield return new Route("GET", $"/api/v1/projects/{p}/intakes/{i}", null, HttpStatusCode.OK, true);
        yield return new Route("PUT", $"/api/v1/projects/{p}/intakes/{i}", Body(s.ConnectionId, s.QueueId, s.IntakeName), HttpStatusCode.OK, true);
        yield return new Route("POST", $"/api/v1/projects/{p}/intakes/{i}/start", null, HttpStatusCode.OK, true);
        yield return new Route("POST", $"/api/v1/projects/{p}/intakes/{i}/stop", null, HttpStatusCode.OK, true);
        yield return new Route("GET", $"/api/v1/projects/{p}/intakes/{i}/messages", null, HttpStatusCode.OK, true);
        yield return new Route("DELETE", $"/api/v1/projects/{p}/intakes/{s.SpareIntakeId}", null, HttpStatusCode.NoContent, true);
        yield return new Route("GET", $"/api/v1/connections/{s.ConnectionId}/revisions/{s.ActiveRevisionId}/mailbox-details", null, HttpStatusCode.OK, false);
        yield return new Route("PUT", $"/api/v1/connections/{s.ConnectionId}/draft/mailbox-details", new { protocol = "imap", server = "imap.iso.example.test", port = 993, security = "implicitTls" }, HttpStatusCode.OK, false);
        yield return new Route("POST", $"/api/v1/connections/{s.ConnectionId}/mailbox-jobs", new { kind = "test" }, HttpStatusCode.Accepted, false);
        yield return new Route("GET", $"/api/v1/connections/{s.ConnectionId}/mailbox-jobs/{s.JobId}", null, HttpStatusCode.OK, false);
    }

    /// <summary>A valid intake write body.</summary>
    private static object Body(Guid connectionId, Guid queueId, string name) => new
    {
        name, connectionId, folder = "INBOX", processedAction = "Keyword", pollIntervalSeconds = 120, maxMessagesPerCycle = 50, allowedKinds = new[] { "pdf" },
        targetKind = "Queue", targetQueueId = queueId,
    };

    /// <summary>Replaces every GUID in the path with a fresh one.</summary>
    private static string Randomise(string path) =>
        string.Join('/', path.Split('/').Select(segment => Guid.TryParse(segment, out _) ? Guid.NewGuid().ToString() : segment));

    /// <summary>Sends one request; the body is returned without the per-request traceId.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, Route route)
    {
        using var request = new HttpRequestMessage(new HttpMethod(route.Method), route.Path);
        if (route.Body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(route.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (response.StatusCode == HttpStatusCode.NotFound && text.Length > 0)
        {
            using var document = JsonDocument.Parse(text);
            text = JsonSerializer.Serialize(document.RootElement.EnumerateObject().Where(p => p.Name != "traceId").ToDictionary(p => p.Name, p => p.Value.ToString()));
        }

        return (response.StatusCode, text);
    }

    /// <summary>The seeded rows of one tenant.</summary>
    private sealed record Seeded(Guid ProjectId, Guid QueueId, Guid ConnectionId, Guid ActiveRevisionId, Guid DraftRevisionId, Guid IntakeId, string IntakeName, Guid SpareIntakeId, Guid JobId);

    /// <summary>Seeds a project, a queue, a mailbox connection (Active revision 1 and Draft revision 2 with details), two Stopped intakes and a Pending job.</summary>
    private static async Task<Seeded> SeedAsync(PersonaTenant tenant)
    {
        var s = new Seeded(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "tst-iso-main-" + Guid.NewGuid().ToString("N")[..8], Guid.NewGuid(), Guid.NewGuid());
        var definition = Guid.NewGuid();
        await ExecAsync(@"
INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, CONCAT(N'tst-Isolation ', LEFT(CONVERT(NVARCHAR(36), @P), 8)), 1, @A);
INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, CONCAT(N'tst-iso-', LEFT(CONVERT(NVARCHAR(36), @Q), 8)));
INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, CONCAT(N'tst-iso-', LOWER(LEFT(CONVERT(NVARCHAR(36), @D), 8))), N'Mailbox', N'imap', N'Mailbox', N'mailbox', @A);
INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, CONCAT(N'tst-iso-mbx-', LEFT(CONVERT(NVARCHAR(36), @C), 8)), @A);
INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy)
VALUES (@R1, @C, @T, 1, N'Draft', N'imaps://imap.iso.example.test:993', N'Mailbox', N'mailbox-intake', @A);
INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R1, N'imap', N'imap.iso.example.test', 993, N'implicitTls');
UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R1;
UPDATE connectors.Connections SET ActiveRevisionId = @R1 WHERE ConnectionId = @C;
INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @A);
INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@LR, @L, @T, 1, N'Create', N'Pending', N'All', @A);
UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @LR;
UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @LR WHERE LinkId = @L;
INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy)
VALUES (@R2, @C, @T, 2, N'Draft', N'imaps://imap.iso.example.test:993', N'Mailbox', N'mailbox-intake', @A);
INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R2, N'imap', N'imap.iso.example.test', 993, N'implicitTls');
INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, TargetKind, TargetQueueId, CreatedBy)
VALUES (@I, @T, @P, @C, @N, N'Stopped', N'INBOX', N'Keyword', N'Queue', @Q, @A),
       (@I2, @T, @P, @C, CONCAT(N'tst-iso-spare-', LEFT(CONVERT(NVARCHAR(36), @I2), 8)), N'Stopped', N'INBOX', N'Keyword', N'Queue', @Q, @A);
INSERT INTO intake.MailboxJobs (JobId, TenantId, ConnectionId, RevisionId, Kind, RequestedBy, Protocol, ServerName, Port, SecurityMode)
VALUES (@J, @T, @C, @R2, N'Test', @A, N'imap', N'imap.iso.example.test', 993, N'implicitTls');",
            ("@P", s.ProjectId), ("@T", tenant.TenantId), ("@A", tenant.Users["Admin"]), ("@B", tenant.Users["Approver"]), ("@Q", s.QueueId), ("@D", definition), ("@C", s.ConnectionId),
            ("@R1", s.ActiveRevisionId), ("@R2", s.DraftRevisionId), ("@I", s.IntakeId), ("@N", s.IntakeName), ("@I2", s.SpareIntakeId), ("@J", s.JobId), ("@L", Guid.NewGuid()), ("@LR", Guid.NewGuid()));
        return s;
    }

    /// <summary>Runs one parameterised SQL batch on the test database.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
