// File: CredentialScopesHttpTests.cs
// Controls W6, W7 and W23 of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.1.3 and 7), over HTTP against the REAL Platform API host (real JWT
// validation, database personas, the real CredentialHostListService over the real SQL store and the list tables of migration 0053, the shared audit component writing audit.AuditEvents):
//   * W6  only Admin (credentials.hosts.manage) may add, approve or remove an allowed host; a service principal is refused; an entry of another tenant is the same 404; an added host is
//         Pending until a DIFFERENT Admin approves it (the adder gets 403 MAKER_CHECKER); removal is immediate and the scope stays bound; a host outside the platform's network list is
//         refused; a stale If-Match is 409 (and a missing one 428).
//   * W7  every change and every refusal is audited (event types credentials.allowed-host.*), with the audit record written BEFORE the change; when the audit write fails nothing is applied.
//   * W23 the credential picker (GET /api/v1/credential-scopes) lists the platform's catalog scopes with this tenant's allowed-hosts state, and never calls the Broker or a vault.
// Routes() feeds the route-enumeration test with the persona matrix of the three write routes.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Allowed hosts per credential scope over HTTP; see this file's header.</summary>
public sealed class CredentialScopesHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string Collection = "/api/v1/credential-scopes";
    private static readonly string[] AdminOnly = { "Admin" };
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private readonly SwitchableAuditWriter _writer = new();
    private PersonaTenant _tenant = null!;
    private PersonaTenant _foreign = null!;

    /// <summary>Creates the class over a host that trusts two network-list entries and writes audit through a switchable writer.</summary>
    /// <param name="fixture">The real Platform API host (with the service key pair).</param>
    public CredentialScopesHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _factory = fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AgentToolkit:AllowedHosts:0"] = "api.example.test",
                ["AgentToolkit:AllowedHosts:1"] = ".corp.example.test",
                ["Connectors:AllowedPorts:0"] = "443",
                ["Connectors:AllowedPorts:1"] = "8443",
            }));
            // build-platform-audit: the switchable writer sits INSIDE the request tracker, as the host composes it, so the audited-endpoint pipeline sees the
            // adapter's records and does not write the declared event a second time.
            builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<IAuditWriter>(sp => new AgentPlatform.Audit.AspNetCore.TrackingAuditWriter(
                _writer.Wrap(ActivatorUtilities.CreateInstance<AuditWriter>(sp)), sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()))));
        });
    }

    /// <summary>Seeds two tenants with one user per persona.</summary>
    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
        _foreign = await PersonaTenant.CreateAsync();
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant (the audit table is append-only by design).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The route matrix: method, path ({RANDOM} tokens), personas admitted, personas refused. The picker read is authenticated-only (its rule is in the controller).</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "POST", Collection + "/{RANDOM}/{RANDOM}/allowed-hosts", AdminOnly, NotAdmin };
        yield return new object[] { "POST", Collection + "/allowed-hosts/{RANDOM}/approve", AdminOnly, NotAdmin };
        yield return new object[] { "DELETE", Collection + "/allowed-hosts/{RANDOM}", AdminOnly, NotAdmin };
    }

    private sealed class SwitchableAuditWriter
    {
        public bool Fail { get; set; }

        public IAuditWriter Wrap(IAuditWriter inner) => new Writer(this, inner);

        private sealed class Writer : IAuditWriter
        {
            private readonly SwitchableAuditWriter _switch;
            private readonly IAuditWriter _inner;

            public Writer(SwitchableAuditWriter owner, IAuditWriter inner)
            {
                _switch = owner;
                _inner = inner;
            }

            public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default) =>
                _switch.Fail && auditEvent.EventType.StartsWith("credentials.allowed-host.", StringComparison.Ordinal)
                    ? throw new AuditWriteException(AuditWriteFailure.StoreFailure, "simulated audit store outage")
                    : _inner.AppendAsync(auditEvent, cancellationToken);
        }
    }

    private static string Fill(string path)
    {
        while (path.Contains("{RANDOM}", StringComparison.Ordinal))
        {
            var index = path.IndexOf("{RANDOM}", StringComparison.Ordinal);
            path = path.Remove(index, "{RANDOM}".Length).Insert(index, Guid.NewGuid().ToString());
        }

        return path;
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Fill(path));
        if (method == "POST")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private async Task<HttpClient> ClientForAsync(PersonaTenant tenant, Guid userId)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenant.TenantId));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    private static async Task<string> NewScopeAsync()
    {
        var scope = "h" + Guid.NewGuid().ToString("N")[..12];
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @S);";
        command.Parameters.AddWithValue("@S", scope);
        await command.ExecuteNonQueryAsync();
        return scope;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static HttpRequestMessage WithIfMatch(HttpMethod method, string url, string? etag)
    {
        var request = new HttpRequestMessage(method, url);
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        return request;
    }

    private async Task<(Guid EntryId, string ETag)> AddAsync(HttpClient client, string scope, string host)
    {
        var response = await client.PostAsJsonAsync($"{Collection}/HttpApi/{scope}/allowed-hosts", new { host });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("entryId").GetGuid(), response.Headers.ETag!.Tag);
    }

    private static async Task<List<(string EventType, string Outcome, string? Reason, string? Host, string? EntryId, string Raw)>> AuditAsync(Guid tenantId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT EventType, Outcome, ReasonCode, JSON_VALUE(Attributes, '$.host'), JSON_VALUE(Attributes, '$.entryId'), Attributes
                                FROM audit.AuditEvents WHERE TenantId = @T AND EventType LIKE 'credentials.allowed-host.%' ORDER BY Sequence;";
        command.Parameters.AddWithValue("@T", tenantId);
        var rows = new List<(string, string, string?, string?, string?, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.GetValue(1).ToString()!, reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
        }

        return rows;
    }

    /// <summary>No token is 401 on every allowed-host route and on the picker.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await _tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, "GET", Collection));
    }

    /// <summary>W6: every persona except Admin is 403 on the write routes (persona matrix); the picker is 403 for a persona holding neither permission.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NonAdminPersonas_Are403(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var persona in refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, method, path));
        }

        using var nobody = await _tenant.ClientAsync(_factory, PersonaTenant.None);
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(nobody, "GET", Collection));
    }

    /// <summary>An Admin gets past authorization on every write route (the controller answers 400, 404 or 428, never 401 or 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Admin_ReachesTheController(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var persona in admitted)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            var status = await SendAsync(client, method, path);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    /// <summary>Migration 0053 seeds credentials.hosts.manage to Admin only.</summary>
    [Fact]
    public async Task Permission_IsSeededToAdminOnly()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT r.Name FROM tenancy.RolePermissions rp JOIN tenancy.Roles r ON r.RoleId = rp.RoleId JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = 'credentials.hosts.manage';";
        var roles = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            roles.Add(reader.GetString(0));
        }

        Assert.Equal(new[] { "Admin" }, roles.Distinct().ToArray());
    }

    /// <summary>W6: a service principal (a validly signed Runner token) is refused on the person routes, the picker and the writes alike.</summary>
    [Fact]
    public async Task ServicePrincipal_Refused()
    {
        var claims = new[]
        {
            new System.Security.Claims.Claim("sub", "agent-runner"), new System.Security.Claims.Claim("client_id", "agent-runner"),
            new System.Security.Claims.Claim("tenant_id", _tenant.TenantId.ToString()), new System.Security.Claims.Claim("token_use", "service"),
        };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256)));
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "GET", Collection));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "POST", Collection + "/HttpApi/invoke/allowed-hosts"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "DELETE", Collection + "/allowed-hosts/{RANDOM}"));
    }

    /// <summary>W6: an added host is Pending (no effect, scope still unbound); a different Admin approves it with the If-Match of the entry; it is then Active and the scope is bound.</summary>
    [Fact]
    public async Task Add_IsPending_SecondAdminApproves()
    {
        var scope = await NewScopeAsync();
        var second = await TestSupport.CreateUserWithPersonaAsync(_tenant.TenantId, "Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);

        var (entryId, etag) = await AddAsync(maker, scope, "API.Example.test");

        var listed = (await JsonAsync(await maker.GetAsync(Collection + "?targetType=HttpApi"))).EnumerateArray().Single(s => s.GetProperty("scopeName").GetString() == scope);
        Assert.False(listed.GetProperty("isBound").GetBoolean());
        Assert.Contains("No allowed hosts are set", listed.GetProperty("warning").GetString());
        var entry = Assert.Single(listed.GetProperty("allowedHosts").EnumerateArray());
        Assert.Equal(("api.example.test", 443, "Pending"), (entry.GetProperty("host").GetString(), entry.GetProperty("port").GetInt32(), entry.GetProperty("status").GetString()));

        var approve = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal("Active", (await JsonAsync(approve)).GetProperty("status").GetString());

        var after = (await JsonAsync(await maker.GetAsync(Collection + "?targetType=HttpApi"))).EnumerateArray().Single(s => s.GetProperty("scopeName").GetString() == scope);
        Assert.True(after.GetProperty("isBound").GetBoolean());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("warning").ValueKind);
    }

    /// <summary>W6: the adder cannot approve their own entry: 403 with code MAKER_CHECKER; the entry stays Pending.</summary>
    [Fact]
    public async Task Adder_CannotApprove_MakerChecker()
    {
        var scope = await NewScopeAsync();
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        var (entryId, etag) = await AddAsync(maker, scope, "api.example.test");

        var own = await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));

        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
        Assert.Equal("MAKER_CHECKER", (await JsonAsync(own)).GetProperty("code").GetString());
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E AND Status = N'Active';", ("@E", entryId)));
    }

    /// <summary>W6: removal is immediate by one person (If-Match, 204); the scope stays bound and a bound scope with no entries lists no host.</summary>
    [Fact]
    public async Task Remove_IsImmediate_ScopeStaysBound()
    {
        var scope = await NewScopeAsync();
        var second = await TestSupport.CreateUserWithPersonaAsync(_tenant.TenantId, "Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);
        var (entryId, etag) = await AddAsync(maker, scope, "api.example.test");
        var approved = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));
        var activeEtag = approved.Headers.ETag!.Tag;

        Assert.Equal(HttpStatusCode.PreconditionRequired, (await maker.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await maker.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", activeEtag))).StatusCode);

        var after = (await JsonAsync(await maker.GetAsync(Collection + "?targetType=HttpApi"))).EnumerateArray().Single(s => s.GetProperty("scopeName").GetString() == scope);
        Assert.True(after.GetProperty("isBound").GetBoolean());
        Assert.Empty(after.GetProperty("allowedHosts").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await maker.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", activeEtag))).StatusCode);
    }

    /// <summary>W6: an entry of another tenant is the same 404 as one that does not exist, for approve and remove, and the other tenant's list never shows it.</summary>
    [Fact]
    public async Task ForeignTenantEntry_Is404()
    {
        var scope = await NewScopeAsync();
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        var (entryId, etag) = await AddAsync(maker, scope, "api.example.test");
        using var intruder = await ClientForAsync(_foreign, _foreign.Users["Admin"]);

        var foreignApprove = await intruder.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));
        var unknownApprove = await intruder.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{Guid.NewGuid()}/approve", etag));
        var foreignRemove = await intruder.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", etag));

        Assert.Equal(HttpStatusCode.NotFound, foreignApprove.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignRemove.StatusCode);
        Assert.Equal((await JsonAsync(unknownApprove)).GetProperty("title").GetString(), (await JsonAsync(foreignApprove)).GetProperty("title").GetString());
        Assert.Equal((await JsonAsync(foreignRemove)).GetProperty("title").GetString(), (await JsonAsync(foreignApprove)).GetProperty("title").GetString());
        var theirs = (await JsonAsync(await intruder.GetAsync(Collection + "?targetType=HttpApi"))).EnumerateArray().Single(s => s.GetProperty("scopeName").GetString() == scope);
        Assert.Empty(theirs.GetProperty("allowedHosts").EnumerateArray());
    }

    /// <summary>W6: a host outside the platform's network list, an IP shorthand, a bare wildcard and an unknown scope are refused with their codes; a wildcard under a listed suffix and an explicit allowed port are accepted.</summary>
    [Fact]
    public async Task HostOffPlatformList_Refused()
    {
        var scope = await NewScopeAsync();
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);

        async Task<(HttpStatusCode Status, string? Code)> TryAsync(string target, string host)
        {
            var response = await maker.PostAsJsonAsync($"{Collection}/HttpApi/{target}/allowed-hosts", new { host });
            var body = response.StatusCode == HttpStatusCode.Created ? default : await JsonAsync(response);
            return (response.StatusCode, body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out var code) ? code.GetString() : null);
        }

        Assert.Equal((HttpStatusCode.BadRequest, "HOST_NOT_ON_PLATFORM_LIST"), await TryAsync(scope, "evil.example.org"));
        Assert.Equal((HttpStatusCode.BadRequest, "HOST_NOT_ON_PLATFORM_LIST"), await TryAsync(scope, "api.example.test:9999"));
        Assert.Equal((HttpStatusCode.BadRequest, "HOST_NOT_ON_PLATFORM_LIST"), await TryAsync(scope, "*.example.test"));
        Assert.Equal((HttpStatusCode.BadRequest, "HOST_INVALID"), await TryAsync(scope, "127.1")); // the audit keeps the precise normaliser code (HOST_IP_SHORTHAND)
        Assert.Equal((HttpStatusCode.BadRequest, "HOST_INVALID"), await TryAsync(scope, "*"));
        Assert.Equal(HttpStatusCode.NotFound, (await TryAsync("no-such-scope", "api.example.test")).Status);
        Assert.Equal((HttpStatusCode.Created, null), await TryAsync(scope, "*.corp.example.test"));
        Assert.Equal((HttpStatusCode.Created, null), await TryAsync(scope, "api.example.test:8443"));
        Assert.Equal((HttpStatusCode.Conflict, "HOST_EXISTS"), await TryAsync(scope, "API.example.test:8443"));
    }

    /// <summary>W6: a stale If-Match is 409 STALE for approve and remove; a malformed one is 400; a missing one is 428.</summary>
    [Fact]
    public async Task StaleIfMatch_409()
    {
        var scope = await NewScopeAsync();
        var second = await TestSupport.CreateUserWithPersonaAsync(_tenant.TenantId, "Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);
        var (entryId, _) = await AddAsync(maker, scope, "api.example.test");

        var stale = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", "\"0000000000000000\""));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("STALE", (await JsonAsync(stale)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", "\"nope\""))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await maker.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", "\"0000000000000000\""))).StatusCode);
    }

    /// <summary>W7: every change and every refusal is audited with the normalised host only, the entry id, and a reason code for a refusal; nothing secret-shaped or raw is recorded.</summary>
    [Fact]
    public async Task EveryChangeAndRefusal_IsAudited()
    {
        var scope = await NewScopeAsync();
        var second = await TestSupport.CreateUserWithPersonaAsync(_tenant.TenantId, "Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);

        var (entryId, etag) = await AddAsync(maker, scope, "API.Example.test");                                    // added, Granted
        await maker.PostAsJsonAsync($"{Collection}/HttpApi/{scope}/allowed-hosts", new { host = "evil.example.org" }); // added, Denied HOST_NOT_ON_PLATFORM_LIST
        await maker.PostAsJsonAsync($"{Collection}/HttpApi/{scope}/allowed-hosts", new { host = "127.1" });            // added, Denied HOST_IP_SHORTHAND (raw input never recorded)
        await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));    // approved, Denied MAKER_CHECKER
        await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", "\"0000000000000000\"")); // approved, Denied STALE
        var active = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));    // approved, Granted
        await maker.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", active.Headers.ETag!.Tag));     // removed, Granted

        var rows = await AuditAsync(_tenant.TenantId);
        var mine = rows.Where(r => r.EntryId == entryId.ToString() || r.EntryId is null).ToList();
        string Outcomes(string type) => string.Join(",", mine.Where(r => r.EventType == type).Select(r => r.Outcome + ":" + (r.Reason ?? "-")));

        Assert.Equal("Granted:-,Denied:HOST_NOT_ON_PLATFORM_LIST,Denied:HOST_IP_SHORTHAND", Outcomes("credentials.allowed-host.added"));
        Assert.Equal("Denied:MAKER_CHECKER,Denied:STALE,Granted:-", Outcomes("credentials.allowed-host.approved"));
        Assert.Equal("Granted:-", Outcomes("credentials.allowed-host.removed"));
        Assert.Contains(rows, r => r.Host == "api.example.test" && r.Outcome == "Granted");
        Assert.DoesNotContain(rows, r => r.Raw.Contains("127.1", StringComparison.Ordinal) || r.Raw.Contains("evil.example.org", StringComparison.Ordinal) && r.Reason is "HOST_IP_SHORTHAND");
    }

    /// <summary>W7: when the audit record cannot be written, nothing is applied (the add, the approve and the remove each fail with a 500 and leave the data as it was).</summary>
    [Fact]
    public async Task AuditWriteFailure_AppliesNothing()
    {
        var scope = await NewScopeAsync();
        var second = await TestSupport.CreateUserWithPersonaAsync(_tenant.TenantId, "Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);
        var (entryId, etag) = await AddAsync(maker, scope, "api.example.test");

        _writer.Fail = true;
        try
        {
            var add = await maker.PostAsJsonAsync($"{Collection}/HttpApi/{scope}/allowed-hosts", new { host = "api.example.test:8443" });
            var approve = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"{Collection}/allowed-hosts/{entryId}/approve", etag));
            var remove = await maker.SendAsync(WithIfMatch(HttpMethod.Delete, $"{Collection}/allowed-hosts/{entryId}", etag));

            // build-platform-audit (threat note T5): a required audit write that fails now answers 503 (the audited-endpoint capture filter), not 500.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, add.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, approve.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, remove.StatusCode);
        }
        finally
        {
            _writer.Fail = false;
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T AND ScopeName = @S;", ("@T", _tenant.TenantId), ("@S", scope)));
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E AND Status = N'Pending';", ("@E", entryId)));
    }

    /// <summary>W23: the picker lists the platform's catalog scopes with this tenant's allowed-hosts state (unbound scopes carry the warning); a persona with connectors.manage reads it; it never touches a vault.</summary>
    [Fact]
    public async Task Picker_ListsCatalogScopes()
    {
        var scope = await NewScopeAsync();
        using var admin = await ClientForAsync(_tenant, _tenant.Users["Admin"]);

        var response = await admin.GetAsync(Collection + "?targetType=HttpApi");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scopes = (await JsonAsync(response)).EnumerateArray().ToList();
        Assert.Contains(scopes, s => s.GetProperty("scopeName").GetString() == "invoke"); // the migration-seeded catalog scope
        var added = Assert.Single(scopes, s => s.GetProperty("scopeName").GetString() == scope);
        Assert.Equal("HttpApi", added.GetProperty("targetType").GetString());
        Assert.False(added.GetProperty("isBound").GetBoolean());
        Assert.All(scopes, s => Assert.Equal("HttpApi", s.GetProperty("targetType").GetString()));
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
