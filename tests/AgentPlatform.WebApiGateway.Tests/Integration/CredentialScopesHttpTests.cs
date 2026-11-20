// File: CredentialScopesHttpTests.cs
// The credential PICKER over HTTP against the REAL Platform API host (real JWT validation, database personas), after build-destination-simplification (owner decision 2026-11-20):
//   * W23 the picker (GET /api/v1/credential-scopes) lists the platform's catalog scopes with this tenant's Active use counts, needs connectors.manage, refuses a service principal and never
//         calls the Broker or a vault. Every scope reads as bound with no warning and no entries: a credential goes only to the destination of the connection a second person approved, so
//         nothing is listed per scope.
//   * The retired allowed-hosts routes (add, approve, remove) no longer exist, even for an Admin, and the credentials.hosts.manage permission is gone (migration 0060).
// The picker is authenticated-only on the route (its rule is answered inside the action), so this class adds nothing to the route-enumeration persona matrix.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The credential picker and the retired allowed-hosts routes over HTTP; see this file's header.</summary>
public sealed class CredentialScopesHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string Collection = "/api/v1/credential-scopes";

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;

    /// <summary>Creates the class over its own derived host of the real Platform API (built on first use, with the service key pair of the fixture).</summary>
    /// <param name="fixture">The real Platform API host (with the service key pair).</param>
    public CredentialScopesHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _factory = fixture.WithWebHostBuilder(_ => { });
    }

    /// <summary>Seeds a tenant with one user per persona.</summary>
    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Sends one request with an empty JSON body for writes and returns the status.</summary>
    /// <param name="client">The client.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path.</param>
    /// <returns>The status code.</returns>
    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("If-Match", "\"0000000000000000\"");
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>Adds a fresh HttpApi scope to the platform catalog.</summary>
    /// <returns>The scope name.</returns>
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

    /// <summary>No token is 401 on the picker.</summary>
    [Fact]
    public async Task NoToken_Is401()
    {
        using var client = await _tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, "GET", Collection));
    }

    /// <summary>A persona without connectors.manage is 403 on the picker.</summary>
    [Fact]
    public async Task PersonaWithoutConnectorsManage_Is403()
    {
        using var nobody = await _tenant.ClientAsync(_factory, PersonaTenant.None);
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(nobody, "GET", Collection));
    }

    /// <summary>A service principal (a validly signed Runner token) is refused on the picker.</summary>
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
    }

    /// <summary>The retired allowed-hosts routes do not exist any more: no endpoint under credential-scopes but the picker read; an Admin's request to each old path is refused (no
    /// endpoint: 403 by the deny-by-default fallback, 404 or 405, never a 2xx) and nothing is written to the deprecated 0053 tables.</summary>
    [Fact]
    public async Task RetiredAllowedHostRoutes_AreGone()
    {
        Assert.Equal(new[] { "GET api/v1/credential-scopes" }, PlatformRoutes.Describe(_factory.Services).Select(r => r.Key).Where(k => k.Contains("credential-scopes", StringComparison.Ordinal)).Distinct().ToArray());
        var scope = await NewScopeAsync();
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var entry = Guid.NewGuid();

        foreach (var (method, path) in new[]
        {
            ("POST", $"{Collection}/HttpApi/{scope}/allowed-hosts"),
            ("POST", $"{Collection}/allowed-hosts/{entry}/approve"),
            ("DELETE", $"{Collection}/allowed-hosts/{entry}"),
        })
        {
            var status = await SendAsync(admin, method, path);
            Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Forbidden, $"{method} {path} answered {(int)status}");
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T;", ("@T", _tenant.TenantId)));
    }

    /// <summary>Migration 0060 retired credentials.hosts.manage: no permission row and no role grant remain.</summary>
    [Fact]
    public async Task HostsManagePermission_IsRetired()
    {
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.Permissions WHERE Code = N'credentials.hosts.manage';"));
    }

    /// <summary>W23: the picker lists the platform's catalog scopes; every scope reads as bound, with no warning and no listed hosts; it never echoes a secret.</summary>
    [Fact]
    public async Task Picker_ListsCatalogScopes()
    {
        var scope = await NewScopeAsync();
        using var admin = await _tenant.ClientAsync(_factory, "Admin");

        var response = await admin.GetAsync(Collection + "?targetType=HttpApi");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var scopes = JsonDocument.Parse(text).RootElement.EnumerateArray().ToList();
        Assert.Contains(scopes, s => s.GetProperty("scopeName").GetString() == "invoke"); // the migration-seeded catalog scope
        var added = Assert.Single(scopes, s => s.GetProperty("scopeName").GetString() == scope);
        Assert.Equal("HttpApi", added.GetProperty("targetType").GetString());
        Assert.True(added.GetProperty("isBound").GetBoolean());
        Assert.Equal(JsonValueKind.Null, added.GetProperty("warning").ValueKind);
        Assert.Equal(0, added.GetProperty("activeConnectionCount").GetInt32());
        Assert.Empty(added.GetProperty("allowedHosts").EnumerateArray());
        Assert.All(scopes, s => Assert.Equal("HttpApi", s.GetProperty("targetType").GetString()));
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
    }
}
