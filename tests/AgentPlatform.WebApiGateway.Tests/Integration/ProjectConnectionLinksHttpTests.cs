// File: ProjectConnectionLinksHttpTests.cs
// [DB] build-project-connections A3 and A6 over HTTP against the REAL Platform API host (real JWT validation, database personas, the real IProjectAccessPolicy with real project
// memberships, the real link service and SQL store, the real Assets service, the real login service with the Development login file, and the shared audit component writing audit.AuditEvents):
//   * who may call: no token 401; a service principal refused; approvals need connectors.publish (a Project Owner without it is 403); a non-member of the project is the same 404; a plain member
//     is 403 PROJECT_ADMIN_REQUIRED;
//   * the lifecycle (request 201, pending queue, approval view, approve, list shapes on both sides, change, withdraw, remove) with the exact JSON property names the Console codes against, and
//     one REQUIRED Granted audit row per change carrying the closed attributes and the project column;
//   * every refusal is a Denied row of the same event type with its fixed code: PROJECT_ADMIN_REQUIRED, MAKER_CHECKER, LINK_EXISTS, CHANGE_PENDING, LOGIN_KIND_NOT_ACCEPTED, LINK_CHANGED,
//     ALREADY_DECIDED, LINK_TARGET_NOT_FOUND; when the required audit write fails the answer is 503 and nothing is created;
//   * D7: CREDENTIAL_ASSET_LINKED on the Assets routes (pair, kind, type, delete) while a live link uses the asset; the Credential kind field and its validation; a project login add (a project admin
//     WITHOUT connectors.manage; the asset in the project, scope derived from "project connection", the project recorded, never a value anywhere); replace rules (project admin, SE-P04 403 and
//     publish for a linked login); the usage route; the kind in the asset list.
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation as the second tenant where a test needs a foreign one) through HeldTenants, lazily on the first call of HeldAsync and
// released in DisposeAsync: the project login and link rules count the tenant's scopes, assets and links. Connection, project and definition names are unique and carry the "tst-" prefix (an active
// connection is immutable and stays behind), so the expected scope names are computed from the stored names, and audit rows are read from the time of the hold.

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.PlatformApi;
using AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The project connection link routes and the login and asset rules around them, over HTTP.</summary>
public sealed class ProjectConnectionLinksHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IDisposable, IAsyncLifetime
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
    private const string Logins = "/api/v1/credential-logins";
    private const string Username = "link-account-5b7e";
    private const string Password = "Pa55!word-with-link-marker-3c9a";
    private const string TwoOperations = "{\"operations\":[{\"key\":\"op_a\",\"displayName\":\"Read invoices\",\"http\":{\"method\":\"GET\",\"path\":\"/a\"}},{\"key\":\"op_b\",\"displayName\":\"Read vendors\",\"http\":{\"method\":\"GET\",\"path\":\"/b\"}}]}";

    private readonly PrincipalKindHttpTests.PlatformFactory _fixture;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "link-http-" + Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over its own derived host.</summary>
    /// <param name="fixture">The real Platform API host (with the service key pair).</param>
    public ProjectConnectionLinksHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _fixture = fixture;
        Directory.CreateDirectory(_folder);
        _factory = fixture.WithWebHostBuilder(builder => { }); // revision 3: the platform takes no login values and has no login store; there is nothing to configure
    }

    /// <summary>The publish-gated link routes the persona matrix lists (method, path); each is proven by ApprovalRoutes_NeedPublish: Author, Project Owner and Viewer are 403 and an Approver is not.</summary>
    /// <returns>The routes.</returns>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/connection-links/pending" };
        yield return new object[] { "GET", "/api/v1/connection-links/revisions/{RANDOM}" };
        yield return new object[] { "POST", "/api/v1/connection-links/revisions/{RANDOM}/approve" };
        yield return new object[] { "POST", "/api/v1/connection-links/revisions/{RANDOM}/reject" };
        yield return new object[] { "POST", "/api/v1/connection-links/revisions/{RANDOM}/login-checks" };
        yield return new object[] { "GET", "/api/v1/connection-links/revisions/{RANDOM}/login-checks/{RANDOM}" };
    }

    private string FilePath => Path.Combine(_folder, "dev-logins.json");

    /// <summary>Disposes the derived host and deletes the temporary folder.</summary>
    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>A tenant with a project, a Project Owner member, an Author member, a shared Credential asset and an active HTTP connection.</summary>
    private sealed record Seed(PersonaTenant Tenant, Guid Project, string ProjectName, Guid Connection, string ConnectionName, string Scope, Guid Asset, Guid OtherAsset);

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

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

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

    private Task<List<AuditRow>> LinkAuditAsync(Guid tenant) => AuditRows.QueryAsync("TenantId = @t AND OccurredAtUtc >= @since AND EventType LIKE N'connectors.link.%'", ("@t", tenant), ("@since", _held!.AuditSince));

    private static async Task<Guid> NewProjectAsync(PersonaTenant t, string name, params (string Persona, string Role)[] members)
    {
        var project = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", project), ("@T", t.TenantId), ("@N", name), ("@U", t.Users["Admin"]));
        foreach (var (persona, role) in members)
        {
            await ExecAsync(
                "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
                ("@P", project), ("@U", t.Users[persona]), ("@T", t.TenantId), ("@R", role));
        }

        return project;
    }

    private static async Task<Guid> NewAssetAsync(Guid tenant, string target, string scope, Guid? project = null, string? kind = null, string? name = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CredentialKind) VALUES (@A, @T, @P, @N, 5, @Ty, @S, @K);",
            ("@A", id), ("@T", tenant), ("@P", project), ("@N", name ?? "login-" + id.ToString("N")), ("@Ty", target), ("@S", scope), ("@K", kind));
        return id;
    }

    /// <summary>Creates an active connection of an engine (a Published definition version with a manifest, an Active revision with the pair and the pointer).</summary>
    private static async Task<(Guid Id, string Name, string Scope)> NewConnectionAsync(PersonaTenant t, string engine = "HttpApi", string provider = "generic", string target = "HttpApi", string manifest = TwoOperations, string? graphMailbox = null, string? pairScope = null)
    {
        var d = Guid.NewGuid();
        var v = Guid.NewGuid();
        var c = Guid.NewGuid();
        var r = Guid.NewGuid();
        var scope = pairScope ?? "s" + Guid.NewGuid().ToString("N")[..12];
        var name = "conn-" + c.ToString("N");
        var admin = t.Users["Admin"];
        var checker = t.Users.TryGetValue("Approver", out var approver) ? approver : t.Users["Author"];
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, @P, N'Test definition', N'globe', @A);
              INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, 1, N'Draft', @M, @A);
              UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @B, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @B, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @A);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @Ty, @S, @A);",
            ("@D", d), ("@T", t.TenantId), ("@K", "d" + d.ToString("N")[..12]), ("@E", engine), ("@P", provider), ("@A", admin), ("@V", v), ("@M", manifest), ("@B", checker),
            ("@H", new string('a', 64)), ("@C", c), ("@N", name), ("@R", r), ("@Ty", target), ("@S", scope));
        if (graphMailbox is not null)
        {
            await ExecAsync("INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, Port, MailboxAddress) VALUES (@T, @C, @R, N'graph', 443, N'ap@example.test');", ("@T", t.TenantId), ("@C", c), ("@R", r));
        }

        if (engine == "Relational")
        {
            // Slice L3: a Relational connection has a destination (the evidence of a link login check is bound to it).
            await ExecAsync(
                "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, N'sql-lab.example.test', 1433, N'Lab', N'Mandatory');",
                ("@T", t.TenantId), ("@C", c), ("@R", r));
        }

        await ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;",
            ("@B", checker), ("@R", r), ("@C", c));
        return (c, name, scope);
    }

    /// <summary>Slice L3: plays the Runner for a clean (read-only) link login check of a revision on a Relational connection, bound to the revision's pair and the connection's Active destination (plain SQL as the database owner).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="revisionId">The link revision.</param>
    private static async Task RecordReadOnlyEvidenceAsync(PersonaTenant t, Guid revisionId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var read = connection.CreateCommand();
        read.CommandText = @"SELECT l.ConnectionId, c.ActiveRevisionId, r.CredentialTargetType, r.CredentialScopeName, rd.ServerName, rd.Port, rd.DatabaseName
            FROM connectors.ProjectConnectionLinkRevisions r INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId
            INNER JOIN connectors.RelationalConnectionDetails rd ON rd.RevisionId = c.ActiveRevisionId WHERE r.RevisionId = @R;";
        read.Parameters.AddWithValue("@R", revisionId);
        Guid connectionId, active;
        string hash;
        await using (var reader = await read.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            connectionId = reader.GetGuid(0);
            active = reader.GetGuid(1);
            hash = AgentPlatform.RelationalEngine.Domain.WriteRightsTarget.Hash(reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt32(5), reader.GetString(6));
        }

        var job = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId) VALUES (@J, @T, @C, @A, @U, N'LinkLoginCheck', @L);",
            ("@J", job), ("@T", t.TenantId), ("@C", connectionId), ("@A", active), ("@U", t.Users["Approver"]), ("@L", revisionId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'links-http-test' WHERE JobId = @J;", ("@J", job));
        await ExecAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ElapsedMs = 5, TestedTargetSha256 = @H WHERE JobId = @J;",
            ("@H", hash), ("@J", job));
    }

    private async Task<Seed> SeedAsync()
    {
        var tenant = (await HeldAsync()).Tenant;
        var projectName = FixedTestData.UniqueName("finance");
        var project = await NewProjectAsync(tenant, projectName, ("Project Owner", "Project Owner"), ("Author", "Author"));
        var (connection, connectionName, scope) = await NewConnectionAsync(tenant);
        var asset = await NewAssetAsync(tenant.TenantId, "HttpApi", scope, name: "Erp login " + Guid.NewGuid().ToString("N")[..6]);
        var other = await NewAssetAsync(tenant.TenantId, "HttpApi", "other" + scope, name: "Other login " + Guid.NewGuid().ToString("N")[..6]);
        return new Seed(tenant, project, projectName, connection, connectionName, scope, asset, other);
    }

    private static object CreateBody(Seed s, string dataScope = "all", string[]? operations = null, Guid? asset = null, Guid? project = null) =>
        new { connectionId = s.Connection, projectId = project ?? s.Project, credentialAssetId = asset ?? s.Asset, dataScope, operations = operations ?? Array.Empty<string>() };

    private async Task<HttpClient> As(Seed s, string persona) => await s.Tenant.ClientAsync(_factory, persona);

    // ------------------------------------------------------------------ who may call

    /// <summary>No token is 401 and a service principal is refused on the link routes.</summary>
    [Fact]
    public async Task NoToken_Is401_AndAServicePrincipalIsRefused()
    {
        var s = await SeedAsync();
        using var anonymous = await s.Tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/projects/{s.Project}/connection-links")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Links, CreateBody(s))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Links}/pending")).StatusCode);

        var claims = new[] { new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", s.Tenant.TenantId.ToString()), new Claim("token_use", "service") };
        var now = DateTime.UtcNow;
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256)));
        using var service = _factory.CreateClient();
        service.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync($"/api/v1/projects/{s.Project}/connection-links")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.PostAsJsonAsync(Links, CreateBody(s))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync($"{Links}/pending")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync($"{Logins}/{s.Asset}/usage")).StatusCode);
    }

    /// <summary>The approval routes need connectors.publish: an Author, a Project Owner and a Viewer are 403 with no change; an Approver is not.</summary>
    [Theory]
    [InlineData("Author")]
    [InlineData("Project Owner")]
    [InlineData("Viewer")]
    public async Task ApprovalRoutes_NeedPublish(string persona)
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        var made = await JsonOf(await owner.PostAsJsonAsync(Links, CreateBody(s)));
        var revision = made.GetProperty("revisionId").GetGuid();
        using var client = await As(s, persona);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Links}/pending")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Links}/revisions/{revision}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Links}/revisions/{revision}/approve", new { comment = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Links}/revisions/{revision}/reject", new { comment = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Links}/revisions/{revision}/login-checks", null)).StatusCode); // slice L3
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Links}/revisions/{revision}/login-checks/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", revision)));
    }

    // ------------------------------------------------------------------ approval tab counts

    /// <summary>GET /api/v1/approvals/counts: the links count is the Pending requests the caller did not make and equals the pending list's entries that are not isOwnRequest.</summary>
    [Fact]
    public async Task ApprovalCounts_LinksCount_ExcludesOwnRequests_AndMatchesTheList()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var admin = await As(s, "Admin");
        using var approver = await As(s, "Approver");
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(Links, CreateBody(s))).StatusCode);
        var adminMade = await admin.PostAsJsonAsync(Links, new { connectionId = s.Connection, projectId = (Guid?)null, credentialAssetId = s.OtherAsset, dataScope = "all", operations = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.Created, adminMade.StatusCode);

        async Task<(int Links, int Total)> CountsOf(HttpClient client)
        {
            var j = await JsonOf(await client.GetAsync("/api/v1/approvals/counts"));
            return (j.GetProperty("links").GetInt32(), j.GetProperty("total").GetInt32());
        }

        // The Approver made neither request: both count, and the list holds the same two entries (none is theirs).
        var forApprover = await JsonOf(await approver.GetAsync($"{Links}/pending"));
        Assert.Equal(2, forApprover.GetArrayLength());
        Assert.Equal(2, forApprover.EnumerateArray().Count(e => !e.GetProperty("isOwnRequest").GetBoolean()));
        Assert.Equal((2, 2), await CountsOf(approver));

        // The Admin made one of the two: the list shows both, the count leaves their own out.
        var forAdmin = await JsonOf(await admin.GetAsync($"{Links}/pending"));
        Assert.Equal(2, forAdmin.GetArrayLength());
        Assert.Equal(1, forAdmin.EnumerateArray().Count(e => !e.GetProperty("isOwnRequest").GetBoolean()));
        Assert.Equal(1, (await CountsOf(admin)).Links);

        // The summary narrows the links count to one project: the Admin sees the owner's project request (their own, outside any project, is left out); a project the caller cannot reach is a 404.
        var since = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-1).ToString("O"));
        var inProject = await JsonOf(await admin.GetAsync($"/api/v1/approvals/summary?projectId={s.Project}&since={since}"));
        Assert.Equal(1, inProject.GetProperty("links").GetInt32());
        var everywhere = await JsonOf(await admin.GetAsync($"/api/v1/approvals/summary?since={since}"));
        Assert.Equal(1, everywhere.GetProperty("links").GetInt32()); // the Admin's own request is left out
        Assert.Equal(HttpStatusCode.NotFound, (await approver.GetAsync($"/api/v1/approvals/summary?projectId={Guid.NewGuid()}&since={since}")).StatusCode);
    }

    // ------------------------------------------------------------------ lifecycle, shapes and audit rows

    /// <summary>The whole lifecycle over HTTP, the exact JSON members, and one Granted audit row per change with the closed attributes and the project column.</summary>
    [Fact]
    public async Task Lifecycle_OverHttp_WithTheDocumentedShapes_AndGrantedAuditRows()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var approver = await As(s, "Approver");

        // Request.
        using var created = await owner.PostAsJsonAsync(Links, CreateBody(s));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var made = await JsonOf(created);
        Assert.Equal(new[] { "linkId", "revisionId", "status" }, made.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal("WaitingForApproval", made.GetProperty("status").GetString());
        var link = made.GetProperty("linkId").GetGuid();
        var revision = made.GetProperty("revisionId").GetGuid();

        // The project side before approval.
        var rows = await JsonOf(await owner.GetAsync($"/api/v1/projects/{s.Project}/connection-links"));
        var row = Assert.Single(rows.EnumerateArray());
        Assert.Equal(
            new[] { "allowSend", "approvedRevisionId", "canChange", "canRemove", "canWithdraw", "connection", "dataScope", "linkId", "login", "operationCount", "operations", "origin", "pendingRevisionId", "project", "status", "usedBy" },
            row.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(("WaitingForApproval", "Requested", "all", 0), (row.GetProperty("status").GetString(), row.GetProperty("origin").GetString(), row.GetProperty("dataScope").GetString(), row.GetProperty("operationCount").GetInt32()));
        Assert.Equal(new[] { "assetId", "kindLabel", "name", "scope" }, row.GetProperty("login").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "id", "name", "typeKey" }, row.GetProperty("connection").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "intakes", "workflows" }, row.GetProperty("usedBy").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(s.ProjectName, row.GetProperty("project").GetProperty("name").GetString());

        // The approvals queue and the approval view (the requester shown by display name only).
        var pending = await JsonOf(await approver.GetAsync($"{Links}/pending"));
        var entry = Assert.Single(pending.EnumerateArray(), e => e.GetProperty("revisionId").GetGuid() == revision);
        Assert.False(entry.GetProperty("isOwnRequest").GetBoolean());
        var view = await JsonOf(await approver.GetAsync($"{Links}/revisions/{revision}"));
        Assert.Equal(
            new[] { "allowSend", "alsoReaches", "approvalBlocked", "approvalBlockedCode", "approvalBlockedMessage", "canApprove", "cannotApproveReason", "changeKind", "connection", "dataScope", "destination", "linkId", "login", "loginCheck", "loginOrigin", "previousAllowSend", "previousDataScope", "previousLogin", "project", "requestedAt", "requestedBy", "revisionId", "status" },
            view.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(("Create", "Pending", true, "This connection's own login"), (view.GetProperty("changeKind").GetString(), view.GetProperty("status").GetString(), view.GetProperty("canApprove").GetBoolean(), view.GetProperty("loginOrigin").GetString()));
        Assert.Equal(await TextAsync("SELECT DisplayName FROM tenancy.Users WHERE UserId = @U;", ("@U", s.Tenant.Users["Project Owner"])), view.GetProperty("requestedBy").GetProperty("displayName").GetString());
        Assert.Equal(new[] { "displayName" }, view.GetProperty("requestedBy").EnumerateObject().Select(p => p.Name).ToArray());

        // Approve.
        using var approved = await approver.PostAsJsonAsync($"{Links}/revisions/{revision}/approve", new { comment = "fine" });
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        row = Assert.Single((await JsonOf(await owner.GetAsync($"/api/v1/projects/{s.Project}/connection-links"))).EnumerateArray());
        Assert.Equal(("Approved", true), (row.GetProperty("status").GetString(), row.GetProperty("canChange").GetBoolean()));

        // The connection side (a publish holder sees every link in full).
        var side = await JsonOf(await approver.GetAsync($"/api/v1/connections/{s.Connection}/project-links"));
        var sideRow = Assert.Single(side.EnumerateArray());
        Assert.Equal(link, sideRow.GetProperty("linkId").GetGuid());
        Assert.False(sideRow.TryGetProperty("connection", out _)); // the connection side's rows have no connection member
        Assert.Equal(s.Asset, sideRow.GetProperty("login").GetProperty("assetId").GetGuid());
        Assert.Equal(revision, sideRow.GetProperty("approvedRevisionId").GetGuid()); // contract gap 1
        Assert.Equal(JsonValueKind.Array, sideRow.GetProperty("operations").ValueKind);
        Assert.Empty(sideRow.GetProperty("operations").EnumerateArray()); // an All link lists none

        // Change (data), withdraw, remove.
        using var change = await owner.PutAsJsonAsync($"{Links}/{link}", new { credentialAssetId = s.Asset, dataScope = "selected", operations = new[] { "op_a" } });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        var changeRevision = (await JsonOf(change)).GetProperty("revisionId").GetGuid();
        using var withdrawn = await owner.PostAsync($"{Links}/revisions/{changeRevision}/withdraw", null);
        Assert.Equal(HttpStatusCode.NoContent, withdrawn.StatusCode);
        using var removed = await owner.DeleteAsync($"{Links}/{link}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty((await JsonOf(await owner.GetAsync($"/api/v1/projects/{s.Project}/connection-links"))).EnumerateArray());

        // The audit rows: one Granted per change, in order, with the closed attributes and the project column; no row holds a comment.
        var audit = (await LinkAuditAsync(s.Tenant.TenantId)).Where(a => a.Outcome == "Granted").ToList();
        Assert.Equal(new[] { "connectors.link.requested", "connectors.link.approved", "connectors.link.change-requested", "connectors.link.withdrawn", "connectors.link.removed" }, audit.Select(a => a.EventType).ToArray());
        var requested = audit[0];
        Assert.Equal(s.Project, requested.ProjectId);
        using var attributes = JsonDocument.Parse(requested.Attributes);
        Assert.Equal(link, attributes.RootElement.GetProperty("linkId").GetGuid());
        Assert.Equal(revision, attributes.RootElement.GetProperty("revisionId").GetGuid());
        Assert.Equal(s.Connection, attributes.RootElement.GetProperty("connectionId").GetGuid());
        Assert.Equal(s.Asset, attributes.RootElement.GetProperty("assetId").GetGuid());
        Assert.Equal(("HttpApi", s.Scope, "All", 0, "Create"), (attributes.RootElement.GetProperty("targetType").GetString(), attributes.RootElement.GetProperty("scopeName").GetString(), attributes.RootElement.GetProperty("dataScope").GetString(), attributes.RootElement.GetProperty("operationCount").GetInt32(), attributes.RootElement.GetProperty("changeKind").GetString()));
        Assert.Equal(s.Tenant.Users["Project Owner"], requested.UserId);
        Assert.Equal(s.Tenant.Users["Approver"], audit[1].UserId);
        Assert.All(audit, a => Assert.DoesNotContain("fine", a.AllText, StringComparison.Ordinal)); // the decision comment is never recorded
        Assert.Equal(("ChangeData", 1), (JsonDocument.Parse(audit[2].Attributes).RootElement.GetProperty("changeKind").GetString(), JsonDocument.Parse(audit[2].Attributes).RootElement.GetProperty("operationCount").GetInt32()));
    }

    /// <summary>The choices route returns the documented shape; a Viewer who is not a member is the same 404; a plain member is 403.</summary>
    [Fact]
    public async Task Choices_AndLinkable_Shapes_AndAccess()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");

        var choices = await JsonOf(await owner.GetAsync($"{Links}/choices?connectionId={s.Connection}&projectId={s.Project}"));

        Assert.Equal(
            new[] { "addLoginReason", "canAddLogin", "connectionName", "connectionTypeKey", "destination", "logins", "needsLogin", "offeredKind", "offeredKindLabel", "operations", "waitingOperations" },
            choices.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "assetId", "isConnectionLogin", "kindLabel", "name", "scope" }, choices.GetProperty("logins")[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "displayName", "key", "kind", "kindLabel" }, choices.GetProperty("operations")[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(s.Asset, choices.GetProperty("logins")[0].GetProperty("assetId").GetGuid()); // the connection's own login first
        var linkable = await JsonOf(await owner.GetAsync($"/api/v1/projects/{s.Project}/linkable-connections"));
        Assert.Contains(linkable.EnumerateArray(), c => c.GetProperty("connectionId").GetGuid() == s.Connection);
        Assert.Equal(new[] { "connectionId", "name", "target", "typeKey" }, linkable[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        using var viewer = await As(s, "Viewer");
        using var author = await As(s, "Author");
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{Links}/choices?connectionId={s.Connection}&projectId={s.Project}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/projects/{s.Project}/connection-links")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync($"{Links}/choices?connectionId={s.Connection}&projectId={s.Project}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"/api/v1/projects/{s.Project}/connection-links")).StatusCode); // a member may see the project's links
    }

    // ------------------------------------------------------------------ refusals are Denied rows

    private static async Task<(HttpStatusCode Status, string Code)> CodeOfAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, body.RootElement.TryGetProperty("code", out var code) ? code.GetString()! : string.Empty);
    }

    /// <summary>Every refusal is a Denied row of the same event type with its fixed code, and changes nothing: PROJECT_ADMIN_REQUIRED, LINK_TARGET_NOT_FOUND, LINK_EXISTS, CHANGE_PENDING, MAKER_CHECKER, ALREADY_DECIDED, LOGIN_KIND_NOT_ACCEPTED.</summary>
    [Fact]
    public async Task EveryRefusal_IsADeniedRow_WithItsFixedCode()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var author = await As(s, "Author");
        using var viewer = await As(s, "Viewer");
        using var admin = await As(s, "Admin");
        using var approver = await As(s, "Approver");

        // A plain member and a non-member.
        Assert.Equal((HttpStatusCode.Forbidden, "PROJECT_ADMIN_REQUIRED"), await CodeOfAsync(await author.PostAsJsonAsync(Links, CreateBody(s))));
        Assert.Equal((HttpStatusCode.NotFound, "LINK_TARGET_NOT_FOUND"), await CodeOfAsync(await viewer.PostAsJsonAsync(Links, CreateBody(s))));

        // LINK_EXISTS and CHANGE_PENDING.
        var made = await JsonOf(await owner.PostAsJsonAsync(Links, CreateBody(s)));
        var link = made.GetProperty("linkId").GetGuid();
        var revision = made.GetProperty("revisionId").GetGuid();
        Assert.Equal((HttpStatusCode.Conflict, "LINK_EXISTS"), await CodeOfAsync(await owner.PostAsJsonAsync(Links, CreateBody(s))));
        using var approved = await approver.PostAsJsonAsync($"{Links}/revisions/{revision}/approve", new { });
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        using var firstChange = await owner.PutAsJsonAsync($"{Links}/{link}", new { credentialAssetId = s.OtherAsset, dataScope = "all", operations = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.OK, firstChange.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "CHANGE_PENDING"), await CodeOfAsync(await owner.PutAsJsonAsync($"{Links}/{link}", new { credentialAssetId = s.Asset, dataScope = "selected", operations = new[] { "op_a" } })));
        var changeRevision = (await JsonOf(firstChange)).GetProperty("revisionId").GetGuid();

        // ALREADY_DECIDED: the second decision on the same revision.
        using var decide = await approver.PostAsJsonAsync($"{Links}/revisions/{changeRevision}/reject", new { comment = "no" });
        Assert.Equal(HttpStatusCode.NoContent, decide.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "ALREADY_DECIDED"), await CodeOfAsync(await approver.PostAsJsonAsync($"{Links}/revisions/{changeRevision}/approve", new { })));
        Assert.Equal((HttpStatusCode.NotFound, "LINK_TARGET_NOT_FOUND"), await CodeOfAsync(await approver.PostAsJsonAsync($"{Links}/revisions/{Guid.NewGuid()}/approve", new { })));

        // MAKER_CHECKER: an Admin (publish holder) approving their OWN request.
        var adminMade = await JsonOf(await admin.PostAsJsonAsync(Links, new { connectionId = s.Connection, projectId = (Guid?)null, credentialAssetId = s.OtherAsset, dataScope = "all", operations = Array.Empty<string>() })); // outside a project: a tenant Admin may
        Assert.Equal((HttpStatusCode.Forbidden, "MAKER_CHECKER"), await CodeOfAsync(await admin.PostAsJsonAsync($"{Links}/revisions/{adminMade.GetProperty("revisionId").GetGuid()}/approve", new { })));

        // LOGIN_KIND_NOT_ACCEPTED: a Microsoft 365 mailbox connection with a password login.
        var (graph, _, graphScope) = await NewConnectionAsync(s.Tenant, "Mailbox", "graph", "Mailbox", "{\"operations\":[]}", graphMailbox: "ap@example.test");
        var password = await NewAssetAsync(s.Tenant.TenantId, "Mailbox", "pw" + graphScope, kind: "UsernamePassword");
        Assert.Equal((HttpStatusCode.BadRequest, "LOGIN_KIND_NOT_ACCEPTED"), await CodeOfAsync(await owner.PostAsJsonAsync(Links, new { connectionId = graph, projectId = s.Project, credentialAssetId = password, dataScope = "all", operations = Array.Empty<string>() })));

        var denied = (await LinkAuditAsync(s.Tenant.TenantId)).Where(a => a.Outcome == "Denied").ToList();
        foreach (var (type, reason) in new[]
        {
            ("connectors.link.requested", "PROJECT_ADMIN_REQUIRED"), ("connectors.link.requested", "LINK_TARGET_NOT_FOUND"), ("connectors.link.requested", "LINK_EXISTS"),
            ("connectors.link.change-requested", "CHANGE_PENDING"), ("connectors.link.approved", "ALREADY_DECIDED"), ("connectors.link.approved", "LINK_TARGET_NOT_FOUND"),
            ("connectors.link.approved", "MAKER_CHECKER"), ("connectors.link.requested", "LOGIN_KIND_NOT_ACCEPTED"),
        })
        {
            Assert.Contains(denied, a => a.EventType == type && a.ReasonCode == reason);
        }

        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", adminMade.GetProperty("revisionId").GetGuid())));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE TenantId = @T AND ConnectionId = @C AND ProjectId = @P;", ("@T", s.Tenant.TenantId), ("@C", s.Connection), ("@P", s.Project)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE TenantId = @T AND ConnectionId = @C;", ("@T", s.Tenant.TenantId), ("@C", graph)));
    }

    private static async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) => Convert.ToInt64(await TextAsync(sql, parameters));

    /// <summary>SE-P10 over HTTP: when the connection was archived after the request, approving is 409 LINK_CHANGED, a Granted row precedes the refusal and a Denied row follows, and the revision stays Pending.</summary>
    [Fact]
    public async Task Approval_AfterTheConnectionWasArchived_IsLinkChanged()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var approver = await As(s, "Approver");
        var made = await JsonOf(await owner.PostAsJsonAsync(Links, CreateBody(s)));
        var revision = made.GetProperty("revisionId").GetGuid();
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", s.Tenant.Users["Admin"]), ("@C", s.Connection));

        Assert.Equal((HttpStatusCode.Conflict, "LINK_CHANGED"), await CodeOfAsync(await approver.PostAsJsonAsync($"{Links}/revisions/{revision}/approve", new { })));

        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", revision)));
        var approvals = (await LinkAuditAsync(s.Tenant.TenantId)).Where(a => a.EventType == "connectors.link.approved").ToList();
        Assert.Equal(new[] { "Granted", "Denied" }, approvals.Select(a => a.Outcome).ToArray());
        Assert.Equal("LINK_CHANGED", approvals[1].ReasonCode);
    }

    /// <summary>When the REQUIRED audit write fails the answer is 503 and nothing is created, changed or removed.</summary>
    [Fact]
    public async Task WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        var made = await JsonOf(await owner.PostAsJsonAsync(Links, CreateBody(s)));
        var link = made.GetProperty("linkId").GetGuid();
        var revision = made.GetProperty("revisionId").GetGuid();
        using var approver = await As(s, "Approver");
        (await approver.PostAsJsonAsync($"{Links}/revisions/{revision}/approve", new { })).EnsureSuccessStatusCode();
        var (otherConnection, _, otherScope) = await NewConnectionAsync(s.Tenant);
        var otherAsset = await NewAssetAsync(s.Tenant.TenantId, "HttpApi", otherScope);

        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(
                ActivatorUtilities.CreateInstance<SqlAuditStore>(sp),
                new[] { "connectors.link.requested", "connectors.link.change-requested", "connectors.link.approved", "connectors.link.rejected", "connectors.link.withdrawn", "connectors.link.removed" },
                grantedOnly: true)))));
        using var failingOwner = await s.Tenant.ClientAsync(failing, "Project Owner");
        using var failingApprover = await s.Tenant.ClientAsync(failing, "Approver");

        using var request = await failingOwner.PostAsJsonAsync(Links, new { connectionId = otherConnection, projectId = s.Project, credentialAssetId = otherAsset, dataScope = "all", operations = Array.Empty<string>() });
        using var change = await failingOwner.PutAsJsonAsync($"{Links}/{link}", new { credentialAssetId = s.Asset, dataScope = "selected", operations = new[] { "op_a" } });
        using var remove = await failingOwner.DeleteAsync($"{Links}/{link}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, request.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, change.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, remove.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE TenantId = @T AND ConnectionId = @C;", ("@T", s.Tenant.TenantId), ("@C", otherConnection)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId = @L AND Status = N'Pending';", ("@L", link)));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L AND RemovedAt IS NULL;", ("@L", link)));

        // An approval fails closed the same way: a second request is approved by nobody while the audit is down.
        var second = await JsonOf(await owner.PostAsJsonAsync(Links, new { connectionId = otherConnection, projectId = s.Project, credentialAssetId = otherAsset, dataScope = "all", operations = Array.Empty<string>() }));
        using var blocked = await failingApprover.PostAsJsonAsync($"{Links}/revisions/{second.GetProperty("revisionId").GetGuid()}/approve", new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        using var rejectBlocked = await failingApprover.PostAsJsonAsync($"{Links}/revisions/{second.GetProperty("revisionId").GetGuid()}/reject", new { comment = "no" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, rejectBlocked.StatusCode);
        using var withdrawBlocked = await failingOwner.PostAsync($"{Links}/revisions/{second.GetProperty("revisionId").GetGuid()}/withdraw", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, withdrawBlocked.StatusCode);
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", second.GetProperty("revisionId").GetGuid())));
    }

    // ------------------------------------------------------------------ the Assets routes (D5, D7)

    private static object CredentialBody(string name, string scope, string? kind = null, Guid? project = null, string target = "HttpApi") =>
        kind is null
            ? new { name, projectId = project, assetTypeName = "Credential", credentialTargetType = target, credentialScopeName = scope }
            : new { name, projectId = project, assetTypeName = "Credential", credentialTargetType = target, credentialScopeName = scope, credentialKind = kind };

    /// <summary>D5: the Credential kind is stored through the Assets route, listed back, kept when omitted, cleared with NotStated, and refused when unknown (400).</summary>
    [Fact]
    public async Task AssetsRoute_CarriesTheCredentialKind()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var name = "Kind login " + Guid.NewGuid().ToString("N")[..6];

        (await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "kind-scope", "UsernamePassword"))).EnsureSuccessStatusCode();
        Assert.Equal("UsernamePassword", await KindListedAsync(admin, name));
        (await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "kind-scope"))).EnsureSuccessStatusCode(); // no kind stated: kept
        Assert.Equal("UsernamePassword", await KindListedAsync(admin, name));
        (await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "kind-scope", "NotStated"))).EnsureSuccessStatusCode();
        Assert.Null(await KindListedAsync(admin, name));
        using var bad = await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "kind-scope", "Password"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    private static async Task<string?> KindListedAsync(HttpClient client, string name)
    {
        var page = await JsonOf(await client.GetAsync("/api/v1/assets?pageSize=100"));
        var item = page.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("name").GetString() == name);
        Assert.NotEqual(Guid.Empty, item.GetProperty("assetId").GetGuid()); // contract gap 2: list items carry assetId
        return item.TryGetProperty("credentialKind", out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() : null;
    }

    /// <summary>D7 over HTTP: while a link uses the asset, changing its pair or kind and deleting it are 409 CREDENTIAL_ASSET_LINKED naming the connection (and audited Denied); after the link is removed they work.</summary>
    [Fact]
    public async Task AssetsRoute_RefusesWhatALinkDependsOn()
    {
        var s = await SeedAsync();
        using var admin = await As(s, "Admin");
        using var owner = await As(s, "Project Owner");
        using var approver = await As(s, "Approver");
        var name = "Linked login " + Guid.NewGuid().ToString("N")[..6];
        (await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "linked-" + s.Scope, "UsernamePassword"))).EnsureSuccessStatusCode();
        var asset = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(36), AssetId) FROM assets.Assets WHERE TenantId = @T AND Name = @N;", ("@T", s.Tenant.TenantId), ("@N", name)))!);
        // The connection's pair must match the asset's for the link to accept it; the asset is shared and its pair unregistered (case d).
        var made = await JsonOf(await owner.PostAsJsonAsync(Links, CreateBody(s, asset: asset)));
        (await approver.PostAsJsonAsync($"{Links}/revisions/{made.GetProperty("revisionId").GetGuid()}/approve", new { })).EnsureSuccessStatusCode();

        using var pair = await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "changed-" + s.Scope, "UsernamePassword"));
        var problem = await JsonOf(pair);
        Assert.Equal(HttpStatusCode.Conflict, pair.StatusCode);
        Assert.Equal("CREDENTIAL_ASSET_LINKED", problem.GetProperty("code").GetString());
        Assert.Equal(new[] { s.ConnectionName }, problem.GetProperty("connections").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.Contains(s.ConnectionName, problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "linked-" + s.Scope, "ApiCredential"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/v1/assets/{Uri.EscapeDataString(name)}")).StatusCode);
        Assert.Equal("UsernamePassword", await KindListedAsync(admin, name));
        var audit = await AuditRows.QueryAsync("TenantId = @t AND OccurredAtUtc >= @since AND Outcome = N'Denied' AND ReasonCode = N'CREDENTIAL_ASSET_LINKED'", ("@t", s.Tenant.TenantId), ("@since", _held!.AuditSince));
        Assert.True(audit.Count >= 3, "every refusal is audited Denied with its code");

        (await owner.DeleteAsync($"{Links}/{made.GetProperty("linkId").GetGuid()}")).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync("/api/v1/assets", CredentialBody(name, "changed-" + s.Scope, "ApiCredential"))).EnsureSuccessStatusCode();
    }

    // ------------------------------------------------------------------ logins (D7): project add, replace, usage

    /// <summary>The body of a TENANT login create (no project, revision 3): the connection name and type come from the client (the wizard has no connection yet); NO value.</summary>
    private static object AddTenant(string connection = "Erp DB", string login = "Finance login", string type = "sql-server") =>
        new { connectionType = type, connectionName = connection, loginName = login, kind = "UsernamePassword" };

    /// <summary>The body of a PROJECT login create (SE-A05, revision 3): the connection is named by id (its name, type and protocol are read server-side); NO value.</summary>
    private static object Add(Guid project, Guid connection, string login = "Finance login") =>
        new { connectionId = connection, loginName = login, kind = "UsernamePassword", projectId = project };

    /// <summary>Creates an Active SQL Server connection with a chosen name (the scope of a project login is derived from "project connection name").</summary>
    private static async Task<Guid> ErpConnectionAsync(PersonaTenant tenant, string? name = null)
    {
        name ??= FixedTestData.UniqueName("e");
        var (id, _, _) = await NewConnectionAsync(tenant, "Relational", "SqlServer", "Relational");
        await ExecAsync("UPDATE connectors.Connections SET Name = @N WHERE ConnectionId = @C;", ("@N", name), ("@C", id));
        return id;
    }

    /// <summary>Builds the scope name a project login derives from "project connection" (lower case, every run of other characters one hyphen), from the names stored in the database. The unique names the tests use stay under the 40 character limit, so nothing is cut.</summary>
    /// <param name="project">The project id.</param>
    /// <param name="connection">The connection id.</param>
    /// <returns>The expected base scope name.</returns>
    private static async Task<string> ExpectedScopeAsync(Guid project, Guid connection)
    {
        var projectName = await TextAsync("SELECT Name FROM projects.Projects WHERE ProjectId = @P;", ("@P", project));
        var connectionName = await TextAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection));
        return System.Text.RegularExpressions.Regex.Replace((projectName + " " + connectionName).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    }

    private void AssertNoSecret(string text)
    {
        Assert.DoesNotContain(Username, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
    }

    /// <summary>A project admin WITHOUT connectors.manage creates a login for their project (revision 3: a pointer, no value): the asset is created in the project with kind UsernamePassword, the scope is derived from "project connection", the project is recorded on the registry row and the audit rows, the answer names the logical vault entry and the field names, nothing is written to any vault file, and a vault check is queued.</summary>
    [Fact]
    public async Task ProjectLoginCreate_ByAProjectAdmin_RecordsTheProject_AndTakesNoValue()
    {
        var tenant = (await HeldAsync()).Tenant;
        var project = await NewProjectAsync(tenant, FixedTestData.UniqueName("p"), ("Project Owner", "Project Owner"), ("Author", "Author"));
        var erp = await ErpConnectionAsync(tenant);
        var scope = await ExpectedScopeAsync(project, erp);
        using var owner = await tenant.ClientAsync(_factory, "Project Owner");

        using var response = await owner.PostAsJsonAsync(Logins, Add(project, erp));

        var text = await response.Content.ReadAsStringAsync();
        AssertNoSecret(text);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(new[] { "assetId", "fields", "kind", "loginName", "scopeName", "targetType", "vaultEntryName" }, body.EnumerateObject().Select(pr => pr.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(scope, body.GetProperty("scopeName").GetString());
        Assert.Equal("Relational", body.GetProperty("targetType").GetString());
        Assert.Equal("UsernamePassword", body.GetProperty("kind").GetString());
        Assert.Equal($"credentials/{tenant.TenantId:D}/relational/{scope}", body.GetProperty("vaultEntryName").GetString());
        Assert.Equal(new[] { "username", "password" }, body.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).ToArray());
        var asset = body.GetProperty("assetId").GetGuid();
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM assets.Assets WHERE AssetId = @A AND TenantId = @T AND ProjectId = @P AND CredentialKind = N'UsernamePassword' AND CredentialScopeName = @S;", ("@A", asset), ("@T", tenant.TenantId), ("@P", project), ("@S", scope)));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S AND ProjectId = @P AND CreatedAsLoginAt IS NOT NULL AND LoginWrittenAt IS NULL;", ("@T", tenant.TenantId), ("@P", project), ("@S", scope)));
        Assert.False(File.Exists(FilePath)); // nothing is written to any vault file
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T AND ScopeName = @S AND [Status] = N'Pending';", ("@T", tenant.TenantId), ("@S", scope)));

        var audit = await AuditRows.QueryAsync("TenantId = @t AND OccurredAtUtc >= @since AND EventType LIKE N'credentials.login.%'", ("@t", tenant.TenantId), ("@since", _held!.AuditSince));
        var granted = Assert.Single(audit, a => a.Outcome == "Granted");
        Assert.Equal("credentials.login.created", granted.EventType);
        Assert.Equal(project, granted.ProjectId);
        using var attributes = JsonDocument.Parse(granted.Attributes);
        Assert.Equal(project, attributes.RootElement.GetProperty("projectId").GetGuid());
        Assert.Equal("UsernamePassword", attributes.RootElement.GetProperty("kind").GetString());
        Assert.All(audit, a => AssertNoSecret(a.AllText));
        Assert.All(audit, a => Assert.DoesNotContain("credentials/", a.AllText, StringComparison.Ordinal));

        // The same name again takes -2; without a projectId the Project Owner persona (no connectors.manage) is 403.
        using var second = await owner.PostAsJsonAsync(Logins, Add(project, erp, login: "Finance login two"));
        Assert.Equal(scope + "-2", (await JsonOf(second)).GetProperty("scopeName").GetString());
        using var tenantLevel = await owner.PostAsJsonAsync(Logins, AddTenant());
        Assert.Equal(HttpStatusCode.Forbidden, tenantLevel.StatusCode);
    }

    /// <summary>A plain member is 403 PROJECT_ADMIN_REQUIRED (Denied row with the project id), a non-member the same 404 as a missing project; nothing is stored.</summary>
    [Fact]
    public async Task ProjectLoginCreate_MemberAndOutsider_AreRefused()
    {
        var tenant = (await HeldAsync()).Tenant;
        var project = await NewProjectAsync(tenant, FixedTestData.UniqueName("p"), ("Author", "Author"));
        using var author = await tenant.ClientAsync(_factory, "Author");
        using var owner = await tenant.ClientAsync(_factory, "Project Owner"); // not a member of THIS project
        var erp = await ErpConnectionAsync(tenant);

        using var member = await author.PostAsJsonAsync(Logins, Add(project, erp));
        using var outsider = await owner.PostAsJsonAsync(Logins, Add(project, erp));
        using var missing = await owner.PostAsJsonAsync(Logins, Add(Guid.NewGuid(), erp));

        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);
        Assert.Equal("PROJECT_ADMIN_REQUIRED", (await JsonOf(member)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        var denied = await AuditRows.QueryAsync("TenantId = @t AND OccurredAtUtc >= @since AND EventType = N'credentials.login.created' AND Outcome = N'Denied'", ("@t", tenant.TenantId), ("@since", _held!.AuditSince));
        Assert.Contains(denied, a => a.ReasonCode == "PROJECT_ADMIN_REQUIRED" && a.ProjectId == project);
    }

    /// <summary>SE-P03 and SE-R07: a project create whose derived scope equals a pair that a Credential asset, or a connection revision (not in the scope registry), already names takes the next suffix, so it never points the vault team at an entry something else already reads.</summary>
    [Fact]
    public async Task ProjectLoginCreate_NeverReusesAnExistingPair()
    {
        var tenant = (await HeldAsync()).Tenant;
        var project = await NewProjectAsync(tenant, FixedTestData.UniqueName("p"), ("Project Owner", "Project Owner"));
        var erp = await ErpConnectionAsync(tenant);
        var scope = await ExpectedScopeAsync(project, erp);
        await NewAssetAsync(tenant.TenantId, "Relational", scope, name: FixedTestData.UniqueName("hand-made"));
        await NewConnectionAsync(tenant, "Relational", "SqlServer", "Relational", pairScope: scope + "-2");
        using var owner = await tenant.ClientAsync(_factory, "Project Owner");

        using var response = await owner.PostAsJsonAsync(Logins, Add(project, erp));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(scope + "-3", (await JsonOf(response)).GetProperty("scopeName").GetString());
        Assert.False(File.Exists(FilePath));
    }

    /// <summary>SE-R07: once a login was created for a pair the pair is Taken from then on, even when the Credential asset is deleted: the next create takes the next suffix.</summary>
    [Fact]
    public async Task ADeletedLoginsPair_StaysTaken()
    {
        var tenant = (await HeldAsync()).Tenant;
        var project = await NewProjectAsync(tenant, FixedTestData.UniqueName("p"), ("Project Owner", "Project Owner"));
        var erp = await ErpConnectionAsync(tenant);
        using var owner = await tenant.ClientAsync(_factory, "Project Owner");
        var scope = await ExpectedScopeAsync(project, erp);
        var first = await JsonOf(await owner.PostAsJsonAsync(Logins, Add(project, erp)));
        await ExecAsync("DELETE FROM assets.Assets WHERE AssetId = @A;", ("@A", first.GetProperty("assetId").GetGuid()));

        using var again = await owner.PostAsJsonAsync(Logins, Add(project, erp, login: "Finance login again"));

        Assert.Equal(scope + "-2", (await JsonOf(again)).GetProperty("scopeName").GetString());
    }

    /// <summary>R3-B2: the replace route is retired for everyone (410 LOGIN_REPLACE_RETIRED, the plain message); nothing is written; a body with values is never read.</summary>
    [Fact]
    public async Task Replace_IsRetired_ForEveryone()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var admin = await As(s, "Admin");
        var loginAsset = (await JsonOf(await owner.PostAsJsonAsync(Logins, Add(s.Project, await ErpConnectionAsync(s.Tenant))))).GetProperty("assetId").GetGuid();

        foreach (var client in new[] { owner, admin })
        {
            using var response = await client.PutAsJsonAsync($"{Logins}/{loginAsset}", new { username = Username, password = Password });
            Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            AssertNoSecret(text);
            var problem = JsonDocument.Parse(text).RootElement;
            Assert.Equal("LOGIN_REPLACE_RETIRED", problem.GetProperty("code").GetString());
            Assert.Equal("Change the login in your vault; the platform reads it from there at run time.", problem.GetProperty("title").GetString());
        }

        Assert.False(File.Exists(FilePath));
        // SE-R3-01: the retired route audits each refused call (Denied, LOGIN_REPLACE_RETIRED); nothing is ever recorded as Granted.
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = N'credentials.login.replaced' AND Outcome <> N'Denied' AND OccurredAtUtc >= @Since;", ("@T", s.Tenant.TenantId), ("@Since", _held!.AuditSince)));
        Assert.Equal(2, await CountAsync("SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = N'credentials.login.replaced' AND Outcome = N'Denied' AND ReasonCode = N'LOGIN_REPLACE_RETIRED' AND OccurredAtUtc >= @Since;", ("@T", s.Tenant.TenantId), ("@Since", _held!.AuditSince)));
    }

    /// <summary>A6: the usage route lists, by pair, every connection and link a login reaches; the project admin reads it for their own project login, a plain member is 403, and no value is in it.</summary>
    [Fact]
    public async Task UsageRoute_ListsWhereALoginIsUsed()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var approver = await As(s, "Approver");
        using var admin = await As(s, "Admin");
        using var author = await As(s, "Author");
        var loginAsset = (await JsonOf(await owner.PostAsJsonAsync(Logins, Add(s.Project, await ErpConnectionAsync(s.Tenant))))).GetProperty("assetId").GetGuid();
        var (sqlConnection, sqlName, _) = await NewConnectionAsync(s.Tenant, "Relational", "SqlServer", "Relational");
        var made = await JsonOf(await owner.PostAsJsonAsync(Links, new { connectionId = sqlConnection, projectId = s.Project, credentialAssetId = loginAsset, dataScope = "all", operations = Array.Empty<string>() }));
        await RecordReadOnlyEvidenceAsync(s.Tenant, made.GetProperty("revisionId").GetGuid());
        (await approver.PostAsJsonAsync($"{Links}/revisions/{made.GetProperty("revisionId").GetGuid()}/approve", new { })).EnsureSuccessStatusCode();

        using var response = await owner.GetAsync($"{Logins}/{loginAsset}/usage");

        var text = await response.Content.ReadAsStringAsync();
        AssertNoSecret(text);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var usage = JsonDocument.Parse(text).RootElement;
        Assert.Equal(new[] { "connections", "kindLabel", "lastChangedAt", "lastChangedByName", "name", "scope" }, usage.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(("project", "SQL login"), (usage.GetProperty("scope").GetString(), usage.GetProperty("kindLabel").GetString()));
        var connection = Assert.Single(usage.GetProperty("connections").EnumerateArray());
        Assert.Equal(new[] { "connectionId", "connectionName", "projectName", "status", "typeKey", "via" }, connection.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal((sqlName, s.ProjectName, "Approved", "link"), (connection.GetProperty("connectionName").GetString(), connection.GetProperty("projectName").GetString(), connection.GetProperty("status").GetString(), connection.GetProperty("via").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Logins}/{loginAsset}/usage")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"{Logins}/{loginAsset}/usage")).StatusCode); // revision cycle 1: a project member sees it (no connectors.manage needed)
        var (shared, _) = await SharedLoginAsync(s);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Logins}/{shared}/usage")).StatusCode); // a shared login: a managing holder sees it
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Logins}/{Guid.NewGuid()}/usage")).StatusCode);
        using var outsider = await As(s, "Approver"); // not a member of the project
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{Logins}/{loginAsset}/usage")).StatusCode); // a project asset of a project the caller cannot reach: the same 404 as a missing one
    }

    /// <summary>Creates a shared (no project) Credential asset of a login type, with its Relational connection, for the usage route.</summary>
    private static async Task<(Guid Asset, (Guid Id, string Name) Connection)> SharedLoginAsync(Seed s)
    {
        var (connection, name, scope) = await NewConnectionAsync(s.Tenant, "Relational", "SqlServer", "Relational");
        var asset = await NewAssetAsync(s.Tenant.TenantId, "Relational", scope, name: "Shared sql login " + Guid.NewGuid().ToString("N")[..6]);
        return (asset, (connection, name));
    }

    /// <summary>SE-A07 / SE-A08 (revision cycle 2): the asset is resolved first (a missing asset, an unreachable project's asset and a non-login type are the same 404 for every caller, even one with no persona); then agents.view is required (403); a shared asset also needs assets.manage, connectors.manage, connectors.publish or tenant Admin (403); a project member with agents.view reads a project asset.</summary>
    [Fact]
    public async Task UsageRoute_ResolvesTheAssetFirst_ThenRequiresAgentsView_AndForSharedAManagingPermission()
    {
        var s = await SeedAsync();
        using var owner = await As(s, "Project Owner");
        using var admin = await As(s, "Admin");
        using var author = await As(s, "Author");
        using var approver = await As(s, "Approver");
        using var viewer = await As(s, "Viewer");
        using var nobody = await As(s, PersonaTenant.None);
        var (shared, _) = await SharedLoginAsync(s);
        var projectLogin = (await JsonOf(await owner.PostAsJsonAsync(Logins, Add(s.Project, await ErpConnectionAsync(s.Tenant))))).GetProperty("assetId").GetGuid();

        // No agents.view (no persona): 403 on a shared asset it could resolve.
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Logins}/{shared}/usage")).StatusCode);
        // agents.view alone (Viewer) on a shared asset: 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"{Logins}/{shared}/usage")).StatusCode);
        // assets.manage (Author, Project Owner), connectors.publish (Approver) and tenant Admin: 200.
        foreach (var client in new[] { author, owner, approver, admin })
        {
            using var ok = await client.GetAsync($"{Logins}/{shared}/usage");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            AssertNoSecret(await ok.Content.ReadAsStringAsync());
        }

        // A project member with agents.view reads a project asset; a non-member (even Viewer or no persona) gets the same 404 as a missing asset, never a 403.
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"{Logins}/{projectLogin}/usage")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{Logins}/{projectLogin}/usage")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nobody.GetAsync($"{Logins}/{projectLogin}/usage")).StatusCode);

        // A missing asset is 404 for every caller; a Credential asset of a type that takes no login (HttpApi) is the same 404.
        foreach (var client in new[] { nobody, viewer, owner, author, approver, admin })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Logins}/{Guid.NewGuid()}/usage")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Logins}/{s.Asset}/usage")).StatusCode);
        }
    }

    /// <summary>SE-A05: on the project path the connection's name and type are read server-side from connectionId (tenant-scoped): the wrong connectionName and connectionType the client sent are ignored, the scope derives from the real name, a missing connectionId is 400, an unknown or another tenant's connection is the same 404, and nothing is stored on a refusal.</summary>
    [Fact]
    public async Task ProjectLoginAdd_ReadsTheConnectionServerSide_AndIgnoresTheClientsNameAndType()
    {
        var tenant = (await HeldAsync(withOther: true)).Tenant;
        var project = await NewProjectAsync(tenant, FixedTestData.UniqueName("p"), ("Project Owner", "Project Owner"));
        var erp = await ErpConnectionAsync(tenant);
        var scope = await ExpectedScopeAsync(project, erp);
        var foreign = _held!.Other!;
        var foreignConnection = await ErpConnectionAsync(foreign);
        using var owner = await tenant.ClientAsync(_factory, "Project Owner");

        using var ok = await owner.PostAsJsonAsync(Logins, Add(project, erp));
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var body = await JsonOf(ok);
        Assert.Equal((scope, "Relational"), (body.GetProperty("scopeName").GetString(), body.GetProperty("targetType").GetString())); // the real name and type, from the connection row

        // A client that sends a wrong connectionName and connectionType next to connectionId is ignored: the row decides.
        using var ignoring = await owner.PostAsJsonAsync(Logins, new { connectionId = erp, connectionType = "browser", connectionName = "Ignored client name", loginName = "second login", kind = "UsernamePassword", projectId = project });
        Assert.Equal(HttpStatusCode.Created, ignoring.StatusCode);
        var second = await JsonOf(ignoring);
        Assert.Equal((scope + "-2", "Relational"), (second.GetProperty("scopeName").GetString(), second.GetProperty("targetType").GetString()));

        using var noConnection = await owner.PostAsJsonAsync(Logins, new { loginName = "x login", kind = "UsernamePassword", projectId = project, connectionName = "Real Erp", connectionType = "sql-server" });
        Assert.Equal(HttpStatusCode.BadRequest, noConnection.StatusCode);
        using var unknown = await owner.PostAsJsonAsync(Logins, Add(project, Guid.NewGuid(), "unknown login"));
        using var other = await owner.PostAsJsonAsync(Logins, Add(project, foreignConnection, "foreign login"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal((await JsonOf(unknown)).GetProperty("title").GetString(), (await JsonOf(other)).GetProperty("title").GetString());
        AssertNoSecret(await other.Content.ReadAsStringAsync());
        Assert.Equal(2, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", foreign.TenantId)));
    }

    /// <summary>Revision cycle 1 (SE-P08 on the usage route): a link of a project the caller cannot reach is listed with the project name "Another project" (the real name never appears); a link of a project the caller reaches keeps its name.</summary>
    [Fact]
    public async Task UsageRoute_ShowsAnotherProject_ForALinkTheCallerCannotReach()
    {
        var s = await SeedAsync();
        var hiddenName = "Hidden " + Guid.NewGuid().ToString("N")[..6];
        var hidden = await NewProjectAsync(s.Tenant, hiddenName);
        using var owner = await As(s, "Project Owner");
        using var admin = await As(s, "Admin");
        using var approver = await As(s, "Approver");
        using var member = await As(s, "Author"); // a member of the project, holds assets.manage (may read a shared login's usage)
        var (shared, (sharedConnection, _)) = await SharedLoginAsync(s);
        foreach (var (client, project) in new[] { (owner, s.Project), (admin, hidden) })
        {
            var made = await JsonOf(await client.PostAsJsonAsync(Links, new { connectionId = sharedConnection, projectId = project, credentialAssetId = shared, dataScope = "all", operations = Array.Empty<string>() }));
            await RecordReadOnlyEvidenceAsync(s.Tenant, made.GetProperty("revisionId").GetGuid());
            (await approver.PostAsJsonAsync($"{Links}/revisions/{made.GetProperty("revisionId").GetGuid()}/approve", new { })).EnsureSuccessStatusCode();
        }

        using var response = await member.GetAsync($"{Logins}/{shared}/usage");

        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(hiddenName, text, StringComparison.Ordinal);
        var projects = JsonDocument.Parse(text).RootElement.GetProperty("connections").EnumerateArray().Select(c => c.GetProperty("projectName").GetString()).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Contains("Another project", projects);
        Assert.Contains(s.ProjectName, projects);
        using var adminResponse = await admin.GetAsync($"{Logins}/{shared}/usage"); // a tenant Admin reaches every project: real names
        Assert.Contains(hiddenName, await adminResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
