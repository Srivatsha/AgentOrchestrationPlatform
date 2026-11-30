// File: PlatformAuditHttpTests.cs
// HTTP tests of build-platform-audit (threat note docs/architecture/threat-models/platform-audit.md) over the REAL Platform API host, real JWT validation,
// real database personas and the real audit store on the test database. Each request carries a unique User-Agent marker, so its audit rows are found by
// the UserAgent column. Proven here:
//   T2  every 401 (TokenMissing, TokenInvalid) and 403 (PermissionMissing with the permission, WrongPrincipalKind) is written, deferred and coalesced;
//       the last-owner guard and the project-not-accessible refusal each write a Denied row with their reason (the HTTP answers are unchanged).
//   T1  every [Audited] user route writes its declared event when reached (table over every audited route, refusal path) and never the unaudited
//       fallback; the success paths of projects, membership and personas write one Granted row with the typed ids and the persona at the time.
//   T5  a required write that fails answers 503 and applies nothing (persona assignment, membership, LLM key, audit export); a best-effort write that
//       fails leaves the action applied.
//   T3/T9 no secret value, key value, asset name, project name, email or display name reaches any column of the new rows (QA-04: every hostile
//         request is asserted 2xx); asset rows carry the asset id (PA-F09), the name digest only for a refused create with no id.
//   T4  a spoofed X-Forwarded-For from an untrusted peer is NULL on a new event.
//   Hash-chain verification passes over the rows written here.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): persona assignment, membership and provider-key writes change the tenant's grants and
// settings (the lock's reset restores them) and the second Admin is the fixed Maker+Checker user granted the Admin persona. Every audit read stays scoped by the request's unique User-Agent marker.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>One stored audit row as these tests read it.</summary>
public sealed record AuditRow(long Sequence, string EventType, string Outcome, string? ReasonCode, Guid? TenantId, Guid? ProjectId, Guid? WorkflowId, Guid? RunId, string PrincipalType, string? PersonaAtTime, string? ForwardedFor, string Attributes, string AllText,
    Guid? WorkflowVersionId = null, Guid? UserId = null, string? ClientId = null, string? CalledEndpoint = null);

/// <summary>Reads audit rows for the tests.</summary>
public static class AuditRows
{
    /// <summary>Reads the rows written for a User-Agent marker, oldest first.</summary>
    /// <param name="marker">The marker.</param>
    /// <returns>The rows.</returns>
    public static async Task<List<AuditRow>> ByUserAgentAsync(string marker) => await QueryAsync("UserAgent = @m", ("@m", marker));

    /// <summary>Waits (bounded) until the rows for a marker satisfy a condition; returns the last read.</summary>
    /// <param name="marker">The marker.</param>
    /// <param name="done">The condition.</param>
    /// <param name="seconds">The bound.</param>
    /// <returns>The rows.</returns>
    public static async Task<List<AuditRow>> WaitAsync(string marker, Func<List<AuditRow>, bool> done, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var rows = await ByUserAgentAsync(marker);
            if (done(rows) || DateTime.UtcNow > deadline)
            {
                return rows;
            }

            await Task.Delay(200);
        }
    }

    /// <summary>Reads rows matching a WHERE clause, oldest first.</summary>
    /// <param name="where">The clause.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>The rows, with every text column concatenated in AllText.</returns>
    public static async Task<List<AuditRow>> QueryAsync(string where, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT Sequence, EventType, Outcome, ReasonCode, TenantId, ProjectId, WorkflowId, RunId, PrincipalType, PersonaAtTime, ForwardedFor, Attributes, " +
            "CONCAT_WS('|', Category, EventType, ReasonCode, CorrelationId, TraceId, NodeId, ClientId, PersonaAtTime, TokenId, TokenIssuer, TokenAudience, CallerIp, ForwardedFor, " +
            "CallerHostReported, UserAgent, CalledMachine, CalledService, CalledServiceVersion, CalledEndpoint, TargetSystem, TargetType, ScopeName, [Role], VaultProvider, Attributes), " +
            "WorkflowVersionId, UserId, ClientId, CalledEndpoint " +
            // CommandTimeout 120 (build-test-stability): the audit chain has one writer at a time and many test hosts and suites append to it, so this scan (a plain
            // committed read, which waits for rows another writer has inserted but not committed) waited behind in-flight appends past the 30 s default.
            $"FROM audit.AuditEvents WHERE {where} ORDER BY Sequence",
            connection)
        {
            CommandTimeout = 120,
        };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<AuditRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            Guid? G(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
            string? S(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            rows.Add(new AuditRow(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), S(3), G(4), G(5), G(6), G(7), reader.GetString(8), S(9), S(10), reader.GetString(11), reader.GetString(12),
                G(13), G(14), S(15), S(16)));
        }

        return rows;
    }
}

/// <summary>An audit store that fails for chosen event types and otherwise uses the real SQL store (the store-failure path of T5).</summary>
public sealed class SelectivelyFailingAuditStore : IAuditStore
{
    private readonly IAuditStore _inner;
    private readonly Func<AuditRecordDraft, bool> _fails;

    /// <summary>Creates the store.</summary>
    /// <param name="inner">The real store.</param>
    /// <param name="failing">The event types whose append fails.</param>
    /// <param name="grantedOnly">When true only Granted appends of those types fail (so a later Error row of the same type, such as AUDIT_WRITE_FAILED, is stored).</param>
    public SelectivelyFailingAuditStore(IAuditStore inner, IEnumerable<string> failing, bool grantedOnly = false)
    {
        _inner = inner;
        var types = failing.ToHashSet(StringComparer.Ordinal);
        _fails = draft => types.Contains(draft.Template.EventType) && (!grantedOnly || draft.Template.Outcome == "Granted");
    }

    /// <inheritdoc/>
    public Task<AuditRecord> AppendAsync(AuditRecordDraft draft, CancellationToken cancellationToken) =>
        _fails(draft)
            ? throw new AuditWriteException(AuditWriteFailure.StoreFailure, "Simulated audit store failure.")
            : _inner.AppendAsync(draft, cancellationToken);

    /// <inheritdoc/>
    public Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken) => _inner.QueryAsync(query, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<AuditRecord> ReadChainAsync(int chainId, long? fromSequence, long? toSequence, CancellationToken cancellationToken) => _inner.ReadChainAsync(chainId, fromSequence, toSequence, cancellationToken);

    /// <inheritdoc/>
    public Task<AuditAnchor?> GetAnchorAsync(int chainId, CancellationToken cancellationToken) => _inner.GetAnchorAsync(chainId, cancellationToken);

    /// <inheritdoc/>
    public Task<(AuditPurgeResult Result, AuditRecord? PurgeEvent)> PurgeAsync(DateTime cutoffUtc, Func<AuditPurgeResult, AuditRecordDraft> buildEvent, CancellationToken cancellationToken) => _inner.PurgeAsync(cutoffUtc, buildEvent, cancellationToken);
}

/// <summary>The platform audit over HTTP; see this file's header.</summary>
public sealed class PlatformAuditHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] FailingTypes = { "identity.persona.assigned", "projects.member.added", "llm.provider-key.set", "audit.exported", "projects.project.created" };

    /// <summary>
    /// QA-01: the reviewed routes that may answer 401 or 403 to an Admin sending an empty body and random ids (the table test fails on any other refusal).
    /// Each is refused for a reason that is not an audit gap; the refusal itself is the coalesced access row.
    /// </summary>
    private static readonly HashSet<string> AdminMayBeRefused = new(StringComparer.Ordinal)
    {
    };

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private long _firstSequence;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public PlatformAuditHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant with one user per persona and remembers the chain head.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _t = _held.Tenant;
        _firstSequence = await PersonaTenant.ScalarAsync("SELECT ISNULL(MAX(Sequence), 0) + 1 FROM audit.AuditEvents WHERE ChainId = 1");
    }

    /// <summary>Releases the held tenant (the audit table is append-only by design: the rows stay, and every read is scoped by a unique User-Agent marker).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    private static string Marker() => "audit-test/" + Guid.NewGuid().ToString("N");

    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> factory, string? persona, string marker)
    {
        var client = await _t.ClientAsync(factory, persona);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    private async Task<Guid> InsertProjectAsync(Guid? ownerUserId = null)
    {
        var project = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", project), ("@T", _t.TenantId), ("@N", FixedTestData.UniqueName("audit")), ("@U", _t.Users["Admin"]));
        if (ownerUserId is { } owner)
        {
            await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Project Owner';",
                ("@P", project), ("@U", owner), ("@T", _t.TenantId));
        }

        return project;
    }

    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>T2: no token is a deferred access.authentication.failed row (TokenMissing, Anonymous); a malformed bearer is TokenInvalid.</summary>
    [Fact]
    public async Task Unauthenticated_401s_AreAudited_WithTheirReason()
    {
        var missing = Marker();
        using (var client = await ClientAsync(_factory, null, missing))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/projects")).StatusCode);
        }

        var invalid = Marker();
        using (var client = await ClientAsync(_factory, null, invalid))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.token");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/projects")).StatusCode);
        }

        var a = Assert.Single(await AuditRows.WaitAsync(missing, r => r.Count > 0));
        Assert.Equal(RequestAuditEventTypes.AuthenticationFailed, a.EventType);
        Assert.Equal("Denied", a.Outcome);
        Assert.Equal("TokenMissing", a.ReasonCode);
        Assert.Equal("Anonymous", a.PrincipalType);
        Assert.Null(a.TenantId);
        Assert.Contains("\"route\":\"api/v1/projects\"", a.Attributes, StringComparison.Ordinal);

        var b = Assert.Single(await AuditRows.WaitAsync(invalid, r => r.Count > 0));
        Assert.Equal("TokenInvalid", b.ReasonCode);
    }

    /// <summary>T2: a persona without the permission is a deferred access.authorization.denied row naming the permission; the user and tenant are recorded.</summary>
    [Fact]
    public async Task PermissionMissing_403_IsAudited_WithThePermission()
    {
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Viewer", marker);
        using var response = await client.PostAsJsonAsync("/api/v1/projects", new { name = "x", description = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // The first-seen session row of the new token is written too (its own lane); only the 403 row is asserted here.
        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == RequestAuditEventTypes.AuthorizationDenied)), r => r.EventType == RequestAuditEventTypes.AuthorizationDenied);
        Assert.Equal("PermissionMissing", row.ReasonCode);
        Assert.Equal(_t.TenantId, row.TenantId);
        Assert.Equal("User", row.PrincipalType);
        Assert.Contains("\"permission\":\"projects.manage\"", row.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(await AuditRows.ByUserAgentAsync(marker), r => r.EventType == "projects.project.created");
    }

    /// <summary>T1 success paths: project create, update, archive, restore, member add and remove, persona assign and revoke each write one Granted row with the ids and persona.</summary>
    [Fact]
    public async Task ProjectMembershipAndPersonaActions_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Admin", marker);
        var created = await client.PostAsJsonAsync("/api/v1/projects", new { name = "audit-" + Guid.NewGuid().ToString("N"), description = "secret plans of alice@example.com" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var project = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("projectId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/v1/projects/{project}", new { name = "audit-" + Guid.NewGuid().ToString("N"), description = (string?)null })).StatusCode);
        var ownerRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Project Owner'");
        var authorRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Author'");
        var member = _t.Users["Author"];
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/v1/projects/{project}/members", new { userId = member, personaRoleId = ownerRole })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/v1/projects/{project}/members", new { userId = _t.Users["Viewer"], personaRoleId = ownerRole })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/projects/{project}/members/{member}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/projects/{project}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/projects/{project}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/personas/assign", new { userId = _t.Users[PersonaTenant.None], personaRoleId = authorRole })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/personas/revoke", new { userId = _t.Users[PersonaTenant.None], personaRoleId = authorRole })).StatusCode);

        var rows = await AuditRows.ByUserAgentAsync(marker);
        string[] expected =
        {
            "projects.project.created", "projects.project.updated", "projects.member.added", "projects.member.added", "projects.member.removed",
            "projects.project.archived", "projects.project.restored", "identity.persona.assigned", "identity.persona.revoked",
        };
        Assert.Equal(expected, rows.Where(r => r.EventType != RequestAuditEventTypes.SessionFirstSeen).Select(r => r.EventType).ToArray());
        Assert.All(rows.Where(r => r.EventType.StartsWith("projects.", StringComparison.Ordinal)), r =>
        {
            Assert.Equal("Granted", r.Outcome);
            Assert.Equal(project, r.ProjectId);
            Assert.Equal("Admin", r.PersonaAtTime);
            Assert.Equal(_t.TenantId, r.TenantId);
        });
        Assert.Contains(member.ToString(), rows.First(r => r.EventType == "projects.member.removed").Attributes, StringComparison.Ordinal);
        Assert.Contains(authorRole.ToString(), rows.First(r => r.EventType == "identity.persona.assigned").Attributes, StringComparison.Ordinal);
        Assert.All(rows, r => Assert.DoesNotContain("alice@example.com", r.AllText, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>T2: the last-owner guard writes a Denied row LAST_PROJECT_OWNER on removal; a demotion (required write) writes Granted then Denied under the same ids (WA-F12).</summary>
    [Fact]
    public async Task LastOwnerRefusals_WriteDeniedRows()
    {
        var owner = _t.Users["Project Owner"];
        var project = await InsertProjectAsync(owner);
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Admin", marker);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/v1/projects/{project}/members/{owner}")).StatusCode);
        var author = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Author'");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/v1/projects/{project}/members", new { userId = owner, personaRoleId = author })).StatusCode);

        var rows = (await AuditRows.ByUserAgentAsync(marker)).Where(r => r.EventType.StartsWith("projects.", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(("projects.member.removed", "Denied", "LAST_PROJECT_OWNER"), (rows[0].EventType, rows[0].Outcome, rows[0].ReasonCode));
        Assert.Equal(("projects.member.added", "Granted"), (rows[1].EventType, rows[1].Outcome));
        Assert.Equal(("projects.member.added", "Denied", "LAST_PROJECT_OWNER"), (rows[2].EventType, rows[2].Outcome, rows[2].ReasonCode));
        Assert.Equal(rows[1].Attributes, rows[2].Attributes);
    }

    /// <summary>T2: a workflow in a project the caller cannot reach answers the same 404 and records PROJECT_NOT_ACCESSIBLE with the project id.</summary>
    [Fact]
    public async Task UnreachableProject_IsAudited_AsProjectNotAccessible_WithTheSame404()
    {
        var project = await InsertProjectAsync(_t.Users["Project Owner"]);
        var workflow = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", workflow), ("@T", _t.TenantId), ("@N", FixedTestData.UniqueName("audit-wf")), ("@U", _t.Users["Admin"]), ("@P", project));
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Author", marker);
        using var hidden = await client.DeleteAsync($"/api/v1/workflows/{workflow}");
        using var missing = await client.DeleteAsync($"/api/v1/workflows/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await hidden.Content.ReadAsStringAsync());

        var rows = (await AuditRows.ByUserAgentAsync(marker)).Where(r => r.EventType == "workflows.workflow.deleted").ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("Denied", "PROJECT_NOT_ACCESSIBLE", (Guid?)project, (Guid?)workflow), (rows[0].Outcome, rows[0].ReasonCode, rows[0].ProjectId, rows[0].WorkflowId));
        Assert.Equal(("Denied", "NOT_FOUND"), (rows[1].Outcome, rows[1].ReasonCode));
    }

    /// <summary>T1: every [Audited] user route, reached by an Admin with an empty body and random ids, writes its declared event and never the unaudited fallback.</summary>
    [Fact]
    public async Task EveryAuditedUserRoute_WritesItsDeclaredEvent_WhenReached()
    {
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Endpoint: e, Audited: e.Metadata.GetMetadata<IAuditedEndpointMetadata>()))
            .Where(x => x.Audited is not null)
            .SelectMany(x => (x.Endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods ?? new List<string>())
                .Select(m => new RouteInfo(m, x.Endpoint.RoutePattern.RawText ?? string.Empty, PlatformRoutes.Normalize(m, x.Endpoint.RoutePattern.RawText ?? string.Empty), false, Array.Empty<AgentPlatform.IdentityAccess.Application.Models.PrincipalKind>(), null, false, false))
                .Select(r => (Route: r, x.Audited!.EventType)))
            .Where(x => !x.Route.Template.TrimStart('/').StartsWith("internal/", StringComparison.Ordinal))
            .ToList();
        Assert.True(routes.Count > 60, "Expected the audited route set, found " + routes.Count);

        var failures = new List<string>();
        var refused = new List<string>();
        foreach (var (route, eventType) in routes)
        {
            var marker = Marker();
            using var client = await ClientAsync(_factory, "Admin", marker);
            // The audit read and export routes scan the tenant's whole (append-only) trail; the held tenant has a long one, so they are read from the time of the hold.
            var path = route.SamplePath.StartsWith("/api/v1/audit/events", StringComparison.Ordinal) ? route.SamplePath + (route.SamplePath.Contains('?') ? "&" : "?") + _held.AuditFromQuery : route.SamplePath;
            using var request = new HttpRequestMessage(new HttpMethod(route.Method), path);
            if (route.Method is "POST" or "PUT" or "PATCH")
            {
                request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request);
            var rows = await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == eventType), seconds: 5);
            var declaredRow = rows.Any(r => r.EventType == eventType);
            if (!declaredRow && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // Refused before the endpoint was reached (the coalesced access row records it); allowed only on the reviewed routes.
                refused.Add(route.Key);
            }
            else if (!declaredRow)
            {
                failures.Add($"{route.Key} answered {(int)response.StatusCode} without a {eventType} row");
            }

            // QA-15: a fallback row may sit in the deferred queue; drain it and read again before deciding none was written.
            await AuditQueueProbe.WaitIdleAsync(_factory.Services);
            rows = await AuditRows.ByUserAgentAsync(marker);
            if (rows.Any(r => r.EventType == RequestAuditEventTypes.RequestUnaudited))
            {
                failures.Add($"{route.Key} wrote the unaudited fallback");
            }
        }

        // QA-01: an Admin with an empty body may be refused with 401/403 ONLY on these reviewed routes; any other refusal is a failure.
        failures.AddRange(refused.Where(k => !AdminMayBeRefused.Contains(k)).Select(k => $"{k} refused the Admin with 401/403 before the endpoint, but is not in the reviewed list"));
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>T5: a required write that fails answers 503 and applies nothing (persona, membership, LLM key, audit export); a best-effort failure leaves the action applied.</summary>
    [Fact]
    public async Task RequiredWriteFailure_Is503_AndNothingIsApplied_ButBestEffortFailureLeavesTheActionApplied()
    {
        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), FailingTypes)))));
        var marker = Marker();
        using var client = await ClientAsync(failing, "Admin", marker);
        var author = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Author'");
        var target = _t.Users[PersonaTenant.None];

        using (var assign = await client.PostAsJsonAsync("/api/v1/personas/assign", new { userId = target, personaRoleId = author }))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, assign.StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE UserId = @U AND RoleId = @R", ("@U", target), ("@R", author)));

        var project = await InsertProjectAsync(_t.Users["Project Owner"]);
        using (var add = await client.PostAsJsonAsync($"/api/v1/projects/{project}/members", new { userId = target, personaRoleId = author }))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, add.StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P AND UserId = @U", ("@P", project), ("@U", target)));

        using (var key = await client.PutAsJsonAsync("/api/v1/llm/provider-keys/openai", new { apiKey = "sk-proj-" + new string('a', 48) }))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, key.StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM llm.TenantProviderKeys WHERE TenantId = @T", ("@T", _t.TenantId)));

        using (var export = await client.GetAsync("/api/v1/audit/events/export?" + _held.AuditFromQuery))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, export.StatusCode);
            Assert.DoesNotContain("Sequence", await export.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // Best effort: the project is created although its audit row could not be written.
        var name = "audit-be-" + Guid.NewGuid().ToString("N");
        using (var created = await client.PostAsJsonAsync("/api/v1/projects", new { name, description = (string?)null }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.Projects WHERE TenantId = @T AND Name = @N", ("@T", _t.TenantId), ("@N", name)));
        Assert.DoesNotContain(await AuditRows.ByUserAgentAsync(marker), r => FailingTypes.Contains(r.EventType) && r.Outcome == "Granted");
    }

    /// <summary>
    /// T3/T9, QA-04, PA-F09: every hostile request below SUCCEEDS (2xx is asserted), and none of its secret-shaped or personal values reaches any column of
    /// any row: an asset secret value and the asset name (the rows carry the asset id instead, PA-F09), tenant and project LLM keys, a project, a workflow
    /// and a chat session named with an e-mail address, a queue item payload and run inputs holding secret-shaped text, an LLM route key and a connector
    /// definition display name that look like keys. (The approval comment is scanned in PlatformAuditApprovalsHttpTests; the invalid-JWT 401 in
    /// PlatformAuditReviewFixesTests.)
    /// </summary>
    [Fact]
    public async Task NoSecretOrPersonalData_ReachesTheNewRows()
    {
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Admin", marker);
        var checkerId = await _held.SecondAsync("Admin");
        using var checker = _factory.CreateClient();
        var checkerToken = await checker.PostAsJsonAsync("/api/v1/dev-auth/token", new AgentPlatform.WebApiGateway.Api.Contracts.DevTokenHttpRequest(checkerId, _t.TenantId));
        checker.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await checkerToken.Content.ReadFromJsonAsync<AgentPlatform.WebApiGateway.Api.Contracts.DevTokenHttpResponse>())!.AccessToken);
        checker.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);

        const string secretValue = "s3cr3t-Value-For-Audit-Scan-0001";
        const string email = "bob.builder@example.com";
        var assetName = "asset-" + Guid.NewGuid().ToString("N")[..8];
        var tenantKey = "sk-proj-" + new string('Z', 48);
        var projectKey = "sk-proj-" + new string('Y', 48);
        var payloadSecret = "sk-proj-" + new string('X', 44);
        var runSecret = "sk-proj-" + new string('W', 44);
        // PA-F13: a short provider-key-shaped route segment (no long run for the base64 or hex rules) is caught by the ProviderApiKey rule.
        var routeKey = "sk-proj-" + new string('V', 24);
        var displayName = "sk-proj-" + new string('U', 40);
        var project = await InsertProjectAsync(_t.Users["Admin"]);

        async Task Ok(Task<HttpResponseMessage> call, string what)
        {
            using var response = await call;
            Assert.True(response.IsSuccessStatusCode, $"{what} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        await Ok(client.PutAsJsonAsync("/api/v1/assets", new { name = assetName, assetTypeName = "Text", textValue = secretValue, isSecret = true }), "asset");
        await Ok(client.PutAsJsonAsync("/api/v1/llm/provider-keys/openai", new { apiKey = tenantKey }), "tenant key");
        await Ok(client.PostAsJsonAsync("/api/v1/projects", new { name = "Project of " + email, description = "Display Name Bob Builder" }), "project");
        await Ok(client.PutAsJsonAsync($"/api/v1/projects/{project}/llm/provider-keys/anthropic", new { apiKey = projectKey }), "project key");
        var workflow = await AuditFlows.CreateWorkflowAsync(client, "Flow of " + email, project);
        await Ok(client.PostAsJsonAsync("/api/v1/workflow-studio/sessions", new { projectId = project, workflowId = (Guid?)null, title = "Chat with " + email }), "chat session");
        using (var queue = await client.PostAsJsonAsync("/api/v1/queues", new { name = "audit-scan-" + Guid.NewGuid().ToString("N")[..8], maxRetries = 1, projectId = (Guid?)null }))
        {
            Assert.Equal(HttpStatusCode.Created, queue.StatusCode);
            var queueId = (await AuditFlows.JsonAsync(queue)).GetProperty("queueId").GetGuid();
            await Ok(client.PostAsJsonAsync($"/api/v1/queues/{queueId}/items", new { specificContentJson = $"{{\"token\":\"{payloadSecret}\",\"owner\":\"{email}\"}}", reference = (string?)null, priority = 0, dueDate = (DateTime?)null }), "queue item");
        }

        var version = await AuditFlows.SaveDraftAsync(client, workflow);
        await Ok(AuditFlows.PromoteAsync(checker, version, "Dev"), "promote");
        AuditFlows.FreshKey(client);
        await Ok(client.PostAsJsonAsync("/api/v1/runs", new AgentPlatform.WebApiGateway.Api.Contracts.StartRunHttpRequest(workflow.ToString(), $"{{\"apiKey\":\"{runSecret}\"}}")), "run");
        var chain = new[] { new { providerId = "anthropic", modelId = "model-one", contextWindowTokens = 200000, inputPricePer1KUsd = 0.003m, outputPricePer1KUsd = 0.015m, enabled = true } };
        await Ok(client.PostAsJsonAsync("/api/v1/llm/routes", new { routeKind = "Alias", routeKey, chain }), "route create");
        await Ok(client.PutAsJsonAsync($"/api/v1/llm/routes/Alias/{routeKey}", new { chain }), "route update");
        await Ok(client.PostAsJsonAsync("/api/v1/connector-definitions", new
        {
            key = "k" + Guid.NewGuid().ToString("N")[..14], engine = "HttpApi", provider = "generic", displayName, description = "d", iconKey = "http",
            manifest = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                manifestVersion = 1, engine = "HttpApi", provider = "generic", version = "1.0.0",
                display = new { name = "Users", description = "Reads users.", iconKey = "http" },
                auth = new { type = "none" },
                connectionParameters = new { type = "object", properties = new { }, additionalProperties = false },
                operations = new[] { new { key = "get_user", displayName = "Get user", category = "Users", description = "One user.", http = new { method = "GET", path = "/users/{id}", recordsPath = "" }, parameters = new[] { new { name = "id", @in = "path", type = "string", required = true } } } },
            })).RootElement,
        }), "connector definition");
        await Ok(client.DeleteAsync("/api/v1/assets/" + Uri.EscapeDataString(assetName)), "asset delete");

        var expectedTypes = new[] { "assets.asset.upserted", "llm.provider-key.set", "projects.project.created", "llm.project-key.set", "workflows.workflow.created", "workflows.chat-session.created", "queues.item.added", "runs.run.started", "llm.route.created", "llm.route.updated", "catalog.connector-definition.created", "assets.asset.deleted" };
        var rows = (await AuditRows.WaitAsync(marker, r => expectedTypes.All(t => r.Any(x => x.EventType == t)))).Where(r => r.EventType != RequestAuditEventTypes.SessionFirstSeen).ToList();
        foreach (var expected in expectedTypes)
        {
            Assert.Contains(rows, r => r.EventType == expected && r.Outcome == "Granted");
        }

        var forbidden = new[] { secretValue, new string('Z', 20), new string('Y', 20), new string('X', 20), new string('W', 20), new string('V', 20), new string('U', 20), email, "Bob Builder", assetName };
        foreach (var row in rows)
        {
            foreach (var value in forbidden)
            {
                Assert.DoesNotContain(value, row.AllText, StringComparison.OrdinalIgnoreCase);
            }
        }

        // PA-F09: the asset rows carry the asset id, not the unsalted name digest.
        var digest = EndpointAuditHttpExtensions.Digest(assetName);
        var upserted = rows.First(r => r.EventType == "assets.asset.upserted");
        var deleted = rows.First(r => r.EventType == "assets.asset.deleted");
        Assert.Contains("\"assetId\":", upserted.Attributes, StringComparison.Ordinal);
        Assert.Contains("\"assetId\":", deleted.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(digest, upserted.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(digest, deleted.Attributes, StringComparison.Ordinal);
        Assert.Contains("\"providerId\":\"openai\"", rows.First(r => r.EventType == "llm.provider-key.set").Attributes, StringComparison.Ordinal);
        Assert.Contains("\"routeKey\":\"invalid\"", rows.First(r => r.EventType == "llm.route.updated").Attributes, StringComparison.Ordinal);
    }

    /// <summary>PA-F09: an asset write refused before any asset exists has no id, so it records the name digest (documented in docs/audit.md).</summary>
    [Fact]
    public async Task RefusedAssetCreate_WithoutAnId_RecordsTheNameDigest()
    {
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Admin", marker);
        var assetName = "asset-" + Guid.NewGuid().ToString("N")[..8];
        using var refused = await client.PutAsJsonAsync("/api/v1/assets", new { name = assetName, assetTypeName = "Integer", integerValue = (long?)null, createOnly = true });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == "assets.asset.upserted")), r => r.EventType == "assets.asset.upserted");
        Assert.Equal("Denied", row.Outcome);
        Assert.Contains(EndpointAuditHttpExtensions.Digest(assetName), row.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain("\"assetId\":", row.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(assetName, row.AllText, StringComparison.Ordinal);
    }

    /// <summary>T4: an X-Forwarded-For header from an untrusted peer is never recorded on a new event.</summary>
    [Fact]
    public async Task SpoofedForwardedFor_IsNull_OnANewEvent()
    {
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Admin", marker);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.77");
        await client.PostAsJsonAsync("/api/v1/projects", new { name = "audit-xff-" + Guid.NewGuid().ToString("N"), description = (string?)null });
        var row = Assert.Single(await AuditRows.ByUserAgentAsync(marker), r => r.EventType == "projects.project.created");
        Assert.Null(row.ForwardedFor);
        Assert.DoesNotContain("203.0.113.77", row.AllText, StringComparison.Ordinal);
    }

    /// <summary>The hash chain verifies over every row written since this class started (new event types included).</summary>
    [Fact]
    public async Task HashChain_Verifies_OverTheNewEvents()
    {
        var marker = Marker();
        using (var client = await ClientAsync(_factory, "Admin", marker))
        {
            await client.PostAsJsonAsync("/api/v1/projects", new { name = "audit-chain-" + Guid.NewGuid().ToString("N"), description = (string?)null });
        }

        Assert.Contains(await AuditRows.ByUserAgentAsync(marker), r => r.EventType == "projects.project.created");
        var result = await _factory.Services.GetRequiredService<IAuditVerifier>().VerifyAsync(new AuditVerifyRange(_firstSequence));
        Assert.True(result.Ok, $"Chain broken at {result.FirstBrokenSequence}: {result.Break}");
        Assert.True(result.RowsChecked > 0);
    }
}
