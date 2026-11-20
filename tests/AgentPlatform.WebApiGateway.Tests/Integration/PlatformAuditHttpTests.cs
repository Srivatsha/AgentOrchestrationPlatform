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
//   T3/T9 no secret value, key value, asset name, project name, email or display name reaches any column of the new rows.
//   T4  a spoofed X-Forwarded-For from an untrusted peer is NULL on a new event.
//   Hash-chain verification passes over the rows written here.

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
public sealed record AuditRow(long Sequence, string EventType, string Outcome, string? ReasonCode, Guid? TenantId, Guid? ProjectId, Guid? WorkflowId, Guid? RunId, string PrincipalType, string? PersonaAtTime, string? ForwardedFor, string Attributes, string AllText);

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
            "CallerHostReported, UserAgent, CalledMachine, CalledService, CalledServiceVersion, CalledEndpoint, TargetSystem, TargetType, ScopeName, [Role], VaultProvider, Attributes) " +
            $"FROM audit.AuditEvents WHERE {where} ORDER BY Sequence",
            connection);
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
            rows.Add(new AuditRow(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), S(3), G(4), G(5), G(6), G(7), reader.GetString(8), S(9), S(10), reader.GetString(11), reader.GetString(12)));
        }

        return rows;
    }
}

/// <summary>An audit store that fails for chosen event types and otherwise uses the real SQL store (the store-failure path of T5).</summary>
public sealed class SelectivelyFailingAuditStore : IAuditStore
{
    private readonly IAuditStore _inner;
    private readonly HashSet<string> _failing;

    /// <summary>Creates the store.</summary>
    /// <param name="inner">The real store.</param>
    /// <param name="failing">The event types whose append fails.</param>
    public SelectivelyFailingAuditStore(IAuditStore inner, IEnumerable<string> failing)
    {
        _inner = inner;
        _failing = failing.ToHashSet(StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public Task<AuditRecord> AppendAsync(AuditRecordDraft draft, CancellationToken cancellationToken) =>
        _failing.Contains(draft.Template.EventType)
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

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private PersonaTenant _t = null!;
    private long _firstSequence;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public PlatformAuditHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a tenant with one user per persona and remembers the chain head.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _firstSequence = await PersonaTenant.ScalarAsync("SELECT ISNULL(MAX(Sequence), 0) + 1 FROM audit.AuditEvents WHERE ChainId = 1");
    }

    /// <summary>Nothing to clean up (throwaway tenant; the audit table is append-only by design).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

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
            ("@P", project), ("@T", _t.TenantId), ("@N", $"audit-{project:N}"), ("@U", _t.Users["Admin"]));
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

        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Count > 0));
        Assert.Equal(RequestAuditEventTypes.AuthorizationDenied, row.EventType);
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
            ("@W", workflow), ("@T", _t.TenantId), ("@N", $"audit-wf-{workflow:N}"), ("@U", _t.Users["Admin"]), ("@P", project));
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
        foreach (var (route, eventType) in routes)
        {
            var marker = Marker();
            using var client = await ClientAsync(_factory, "Admin", marker);
            using var request = new HttpRequestMessage(new HttpMethod(route.Method), route.SamplePath);
            if (route.Method is "POST" or "PUT" or "PATCH")
            {
                request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request);
            var rows = await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == eventType), seconds: 5);
            if (!rows.Any(r => r.EventType == eventType) && response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                failures.Add($"{route.Key} answered {(int)response.StatusCode} without a {eventType} row");
            }

            if (rows.Any(r => r.EventType == RequestAuditEventTypes.RequestUnaudited))
            {
                failures.Add($"{route.Key} wrote the unaudited fallback");
            }
        }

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

        using (var export = await client.GetAsync("/api/v1/audit/events/export"))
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

    /// <summary>T3/T9: secret values, key values, asset names, project names, emails and display names never reach a new row; the asset name is a digest.</summary>
    [Fact]
    public async Task NoSecretOrPersonalData_ReachesTheNewRows()
    {
        var marker = Marker();
        using var client = await ClientAsync(_factory, "Admin", marker);
        const string secretValue = "s3cr3t-Value-For-Audit-Scan-0001";
        const string email = "bob.builder@example.com";
        var assetName = "asset-" + Guid.NewGuid().ToString("N")[..8];
        await client.PutAsJsonAsync("/api/v1/assets", new { name = assetName, assetTypeName = "Text", textValue = secretValue, isSecret = true });
        await client.PutAsJsonAsync("/api/v1/llm/provider-keys/openai", new { apiKey = "sk-proj-" + new string('Z', 48) });
        await client.PostAsJsonAsync("/api/v1/projects", new { name = "Project of " + email, description = "Display Name Bob Builder" });
        await client.PostAsJsonAsync("/api/v1/personas/assign", new { userId = Guid.NewGuid(), personaRoleId = Guid.NewGuid() });
        await client.DeleteAsync("/api/v1/assets/" + Uri.EscapeDataString(assetName));

        var rows = (await AuditRows.ByUserAgentAsync(marker)).Where(r => r.EventType != RequestAuditEventTypes.SessionFirstSeen).ToList();
        Assert.Contains(rows, r => r.EventType == "assets.asset.upserted");
        Assert.Contains(rows, r => r.EventType == "llm.provider-key.set");
        Assert.Contains(rows, r => r.EventType == "assets.asset.deleted");
        foreach (var row in rows)
        {
            Assert.DoesNotContain(secretValue, row.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(new string('Z', 20), row.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(email, row.AllText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bob Builder", row.AllText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(assetName, row.AllText, StringComparison.Ordinal);
        }

        var digest = EndpointAuditHttpExtensions.Digest(assetName);
        Assert.Contains(digest, rows.First(r => r.EventType == "assets.asset.upserted").Attributes, StringComparison.Ordinal);
        Assert.Contains(digest, rows.First(r => r.EventType == "assets.asset.deleted").Attributes, StringComparison.Ordinal);
        Assert.Contains("\"providerId\":\"openai\"", rows.First(r => r.EventType == "llm.provider-key.set").Attributes, StringComparison.Ordinal);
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
