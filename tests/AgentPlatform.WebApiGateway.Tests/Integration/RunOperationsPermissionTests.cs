// File: RunOperationsPermissionTests.cs
// A permission test for EVERY route section 22 added or changed on the Gateway, against the real
// host (real JWT bearer validation, real authorization policies, real tenant resolution) via the same
// WebApplicationFactory the other Gateway HTTP tests share. For each route: no token is 401, a role
// the policy excludes is 403, and a role it admits is neither 401 nor 403 (the request then reaches
// the controller and fails for its own reason - an unknown id is 404, an unreachable Approvals
// service is 503).
//
// No test-only authentication handler is involved: tokens come from the Gateway's own dev token
// endpoint and are validated by the production JwtBearer configuration.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Permission matrix for the run-operations routes - see this file's own header.</summary>
public sealed class RunOperationsPermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public RunOperationsPermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Every route under test: method, path factory, roles admitted, and the roles refused.</summary>
    public static IEnumerable<object[]> Routes()
    {
        string[] readers = { PlatformRoles.Operator, PlatformRoles.Viewer, PlatformRoles.Approver, PlatformRoles.Admin };
        yield return new object[] { "GET", "/api/v1/runs?status=Cancelled", readers, Array.Empty<string>() };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER", readers, Array.Empty<string>() };
        yield return new object[] { "GET", "/api/v1/runs/PLACEHOLDER/timeline", readers, Array.Empty<string>() };
        yield return new object[] { "POST", "/api/v1/runs/PLACEHOLDER/cancel", new[] { PlatformRoles.Operator, PlatformRoles.Admin }, new[] { PlatformRoles.Viewer, PlatformRoles.Approver } };
        yield return new object[] { "POST", "/api/v1/runs/PLACEHOLDER/rerun", new[] { PlatformRoles.Operator, PlatformRoles.Admin }, new[] { PlatformRoles.Viewer, PlatformRoles.Approver } };
        yield return new object[] { "GET", "/api/v1/approvals", new[] { PlatformRoles.Approver, PlatformRoles.Admin }, new[] { PlatformRoles.Viewer, PlatformRoles.Operator } };
        yield return new object[] { "GET", "/api/v1/approvals/PLACEHOLDER", new[] { PlatformRoles.Approver, PlatformRoles.Admin }, new[] { PlatformRoles.Viewer, PlatformRoles.Operator } };
        yield return new object[] { "POST", "/api/v1/approvals/PLACEHOLDER/resolve", new[] { PlatformRoles.Approver, PlatformRoles.Admin }, new[] { PlatformRoles.Viewer, PlatformRoles.Operator } };
    }

    private async Task<HttpStatusCode> SendAsync(string method, string path, string? role)
    {
        var client = _factory.CreateClient();
        if (role is not null)
        {
            var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(Guid.NewGuid(), Guid.NewGuid(), role));
            tokenResponse.EnsureSuccessStatusCode();
            var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var url = path.Replace("PLACEHOLDER", Guid.NewGuid().ToString());
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
        {
            request.Content = path.EndsWith("/resolve", StringComparison.Ordinal)
                ? JsonContent.Create(new ResolveApprovalHttpRequest("approved", null))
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
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(method, path, role: null));
    }

    /// <summary>A role the route's policy excludes: 403 (a Viewer cannot cancel or rerun).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RefusedRoles_Are403(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var role in refused)
        {
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(method, path, role));
        }
    }

    /// <summary>A role the policy admits gets past authentication and authorization (it is neither 401 nor 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AdmittedRoles_ReachTheController(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var role in admitted)
        {
            var status = await SendAsync(method, path, role);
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
        var client = _factory.CreateClient();
        var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(Guid.NewGuid(), Guid.NewGuid(), PlatformRoles.Operator));
        var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.PostAsJsonAsync(path.Replace("PLACEHOLDER", Guid.NewGuid().ToString()), new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
