// File: RunOperationsPermissionTests.cs
// The Gateway's permission matrix (build-permission-enforcement), against the real host: real JWT
// bearer validation, real PermissionAuthorizationHandler, the real EfPermissionChecker over the real
// SQL Server personas, and real tenant resolution, via the same WebApplicationFactory the other
// Gateway HTTP tests share. For every route that carries a permission policy (runs, approvals,
// connector catalog, dashboard, project metrics) and for session/me: no token is 401, a persona
// without the permission is 403, and a persona with it is neither 401 nor 403 (the request then
// reaches the controller and fails for its own reason - an unknown id is 404, an unreachable
// Approvals service is 503).
//
// The tokens carry identity only (sub and tenant_id from the dev issuer); authority comes from the
// tenancy.TenantUserRoles rows seeded per test. A persona change taking effect on the next request,
// with the same token, is proven here too.
// Tenants and users are the fixed ones of tests/Shared/FixedTestData.cs: the matrix runs in Test Main with one fixed user per persona; the persona change
// (the only test that alters a persona) runs in Test Settings, on its fixed Author, under FixedTestData.LockAsync.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Persona-based permission matrix for the Gateway routes - see this file's own header.</summary>
public sealed class RunOperationsPermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    /// <summary>The persona label for a tenant member who holds no persona at all.</summary>
    private const string None = "None";

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private Guid _tenantId;
    private readonly Dictionary<string, Guid> _userByPersona = new();

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public RunOperationsPermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Uses the fixed Test Main tenant with its fixed user per persona, plus the member with no persona.</summary>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Map each persona to its fixed Test Main user and "None" to the No Access member.</remarks>
    public async Task InitializeAsync()
    {
        await FixedTestData.EnsureAsync();
        _tenantId = FixedTestData.TestMain;
        foreach (var persona in new[] { "Admin", "Project Owner", "Author", "Approver", "Viewer" })
        {
            _userByPersona[persona] = TestSupport.MainUserFor(persona);
        }

        _userByPersona[None] = FixedTestData.Users.MainNoAccess;
    }

    /// <summary>Nothing to clean up: no row is created (the fixed users and tenant are shared).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly string[] All = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };

    /// <summary>Every route under test: method, path, personas admitted, personas refused.</summary>
    public static IEnumerable<object[]> Routes()
    {
        var runWriters = new[] { "Admin", "Project Owner", "Author" };
        var notRunWriters = new[] { "Approver", "Viewer", None };
        var approvers = new[] { "Admin", "Project Owner", "Approver" };
        var notApprovers = new[] { "Author", "Viewer", None };
        var noneOnly = new[] { None };

        yield return new object[] { "GET", "/api/v1/runs?status=Cancelled", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER/timeline", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER/steps/PLACEHOLDER?visit=1", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER/steps", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER/steps/PLACEHOLDER/payload?part=output", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER/steps/PLACEHOLDER/tool-calls/0/payload?part=result", All, noneOnly };
        yield return new object[] { "POST", "/api/v1/runs", runWriters, notRunWriters };
        yield return new object[] { "POST", "/api/v1/runs/PLACEHOLDER/cancel", runWriters, notRunWriters };
        yield return new object[] { "POST", "/api/v1/runs/PLACEHOLDER/rerun", runWriters, notRunWriters };
        yield return new object[] { "GET", "/api/v1/approvals", approvers, notApprovers };
        yield return new object[] { "GET", "/api/v1/approvals/counts", approvers, notApprovers };
        yield return new object[] { "GET", "/api/v1/approvals/summary?since=2026-11-23T00:00:00Z", approvers, notApprovers };
        yield return new object[] { "GET", "/api/v1/approvals/PLACEHOLDER", approvers, notApprovers };
        yield return new object[] { "POST", "/api/v1/approvals/PLACEHOLDER/resolve", approvers, notApprovers };
        yield return new object[] { "GET", "/api/v1/connector-catalog", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/dashboard/summary", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/dashboard/daily", All, noneOnly }; // console polish part 3: same gate as the summary
        yield return new object[] { "GET", "/api/v1/projects/PLACEHOLDER/metrics", All, noneOnly };
        yield return new object[] { "GET", "/api/v1/session/me", All.Append(None).ToArray(), Array.Empty<string>() };
    }

    /// <summary>Builds a client carrying an identity-only token for the persona's user, or no token when <paramref name="persona"/> is null.</summary>
    private Task<HttpClient> ClientForAsync(string? persona) =>
        persona is null ? ClientForAsync(null, _tenantId) : ClientForAsync(_userByPersona[persona], _tenantId);

    /// <summary>Builds a client carrying an identity-only token for a user in a tenant, or no token when <paramref name="userId"/> is null.</summary>
    /// <param name="userId">The user, or null for an anonymous client.</param>
    /// <param name="tenantId">The tenant the token names.</param>
    /// <returns>The client, which also sends a fresh Idempotency-Key.</returns>
    private async Task<HttpClient> ClientForAsync(Guid? userId, Guid tenantId)
    {
        var client = _factory.CreateClient();
        if (userId is not null)
        {
            var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId.Value, tenantId));
            tokenResponse.EnsureSuccessStatusCode();
            var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    /// <summary>Sends one request, replacing PLACEHOLDER with a fresh GUID, and returns the status.</summary>
    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        var url = path.Replace("PLACEHOLDER", Guid.NewGuid().ToString());
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
        {
            request.Content = path.EndsWith("/resolve", StringComparison.Ordinal)
                ? JsonContent.Create(new ResolveApprovalHttpRequest("approved", null))
                : path == "/api/v1/runs"
                    ? JsonContent.Create(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"))
                    : JsonContent.Create(new { });
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>No token: 401 on every route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await ClientForAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
    }

    /// <summary>A persona without the route's permission: 403 (a Viewer cannot cancel; a user with no persona cannot read runs).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RefusedPersonas_Are403(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var persona in refused)
        {
            using var client = await ClientForAsync(persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, method, path));
        }
    }

    /// <summary>A persona holding the permission gets past authentication and authorization (neither 401 nor 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AdmittedPersonas_ReachTheController(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var persona in admitted)
        {
            using var client = await ClientForAsync(persona);
            var status = await SendAsync(client, method, path);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    /// <summary>The cancel and rerun routes need an Idempotency-Key like every other write.</summary>
    [Theory]
    [InlineData("/api/v1/runs/PLACEHOLDER/cancel")]
    [InlineData("/api/v1/runs/PLACEHOLDER/rerun")]
    public async Task WriteRoutes_WithoutIdempotencyKey_Are400(string path)
    {
        using var client = await ClientForAsync("Author");
        client.DefaultRequestHeaders.Remove("Idempotency-Key");

        using var response = await client.PostAsJsonAsync(path.Replace("PLACEHOLDER", Guid.NewGuid().ToString()), new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// A persona change takes effect on the very next request with the SAME token: the token carries
    /// no role, so revoking the persona closes access immediately and granting one opens it.
    /// </summary>
    [Fact]
    public async Task PersonaChange_TakesEffectOnNextRequest_WithTheSameToken()
    {
        await using var settings = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        using var client = await ClientForAsync(FixedTestData.Users.SettingsAuthor, FixedTestData.TestSettings);
        var cancelPath = "/api/v1/runs/PLACEHOLDER/cancel";

        Assert.NotEqual(HttpStatusCode.Forbidden, await SendAsync(client, "POST", cancelPath));

        await TestSupport.GrantPersonaAsync(FixedTestData.TestSettings, FixedTestData.Users.SettingsAuthor, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "POST", cancelPath));

        await TestSupport.GrantPersonaAsync(FixedTestData.TestSettings, FixedTestData.Users.SettingsAuthor, "Admin");
        Assert.NotEqual(HttpStatusCode.Forbidden, await SendAsync(client, "POST", cancelPath));
    }

    /// <summary>The dev token carries identity only: no role claim, whatever the caller asks for.</summary>
    [Fact]
    public async Task DevToken_CarriesNoRoleClaim_EvenWhenARoleIsRequested()
    {
        using var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new { userId = Guid.NewGuid(), tenantId = Guid.NewGuid(), role = "Admin" });
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;

        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token);

        Assert.DoesNotContain(jwt.Claims, c => c.Type == "role");
        Assert.Contains(jwt.Claims, c => c.Type == "sub");
        Assert.Contains(jwt.Claims, c => c.Type == "tenant_id");
    }

    /// <summary>session/me returns the permission codes the caller's persona grants, from the real database.</summary>
    [Fact]
    public async Task SessionMe_ReturnsPermissionCodes_ForTheCallersPersona()
    {
        using var viewer = await ClientForAsync("Viewer");
        var viewerBody = await (await viewer.GetAsync("/api/v1/session/me")).Content.ReadFromJsonAsync<SessionProfileHttpResponse>();
        Assert.Equal(new[] { "agents.view", "runs.view", "workflows.view" }, viewerBody!.PermissionCodes);

        using var none = await ClientForAsync(None);
        var noneBody = await (await none.GetAsync("/api/v1/session/me")).Content.ReadFromJsonAsync<SessionProfileHttpResponse>();
        Assert.Empty(noneBody!.PermissionCodes);

        using var approver = await ClientForAsync("Approver");
        var approverBody = await (await approver.GetAsync("/api/v1/session/me")).Content.ReadFromJsonAsync<SessionProfileHttpResponse>();
        Assert.Contains("workflows.promote", approverBody!.PermissionCodes);
        Assert.DoesNotContain("workflows.author", approverBody.PermissionCodes);
    }
}
