// File: SessionIntegrationTests.cs
// Real, end-to-end HTTP tests via WebApplicationFactory<Program> for GET /api/v1/session/me - see
// SessionController.cs's own header for the real UX bug this endpoint fixes. Follows
// AuthAndHealthIntegrationTests.cs's exact pattern (a real running host, a real JWT, the real
// local SQL Server at .\SRI / the test database) rather than resolving ISessionProfileReader from a
// hand-built container, so the whole path - JWT -> ClaimBasedTenantResolutionStrategy ->
// SessionController.ResolveTenantId/ResolveUserId -> EfSessionProfileReader -> real
// tenancy.Tenants/tenancy.Users rows - is proven together, not piecemeal.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>End-to-end HTTP tests against a real, running Web API Gateway host for <c>GET /api/v1/session/me</c> - see this file's own header.</summary>
public sealed class SessionIntegrationTests : IClassFixture<SessionIntegrationTests.GatewayFactory>
{
    private readonly GatewayFactory _factory;

    /// <summary>Creates the test class over the shared <see cref="GatewayFactory"/> xUnit provides once per test class.</summary>
    /// <param name="factory">The real, running host to send HTTP requests against.</param>
    public SessionIntegrationTests(GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Api host against the shared real database and a dedicated test task hub - a distinct hub name from AuthAndHealthIntegrationTests' own factory, so the two test classes' hosts never contend over the same Durable Task schema/lock.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // The host reads its connection strings eagerly in Program, before test-supplied configuration is
            // applied, and its Development appsettings name the shared development database; environment
            // variables are added after that file, so this is what points the host at the test database.
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                    ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                    ["DurableTask:TaskHubName"] = "AgentPlatformGatewaySessionTests",
                    // Private DTF schema, NOT the shared "dt": the SQL provider does not isolate by task hub
                    // name, so Pending instances these tests dispatch on "dt" were being picked up (and
                    // failed) by any Agent Runner worker on the same database, e.g. the dev stack's.
                    ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                    ["Gateway:Environment"] = "Dev"
                });
            });

            // Same test-only fallback tenant resolution strategy AuthAndHealthIntegrationTests
            // registers - unused by the real HTTP requests below (those resolve their tenant from
            // the JWT's own "tenant_id" claim via ClaimBasedTenantResolutionStrategy, tried
            // first), kept only for parity with this suite's established factory shape.
            builder.ConfigureTestServices(services =>
                services.AddTenantResolutionStrategy<TestSupport.FixedTenantResolutionStrategy>());
        }
    }

    /// <summary>Requests a dev-only token from <c>POST /api/v1/dev-auth/token</c> and returns its encoded JWT.</summary>
    private async Task<string> IssueTokenAsync(HttpClient client, Guid userId, Guid tenantId)
    {
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>();
        return body!.AccessToken;
    }

    /// <summary>Verifies a request carrying no bearer token is rejected by real JWT authentication with 401.</summary>
    [Fact]
    public async Task Me_NoToken_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/session/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// The core happy path and the core security guarantee in one test: a signed-in caller gets
    /// back THEIR OWN real tenant name and display name - the exact real
    /// tenancy.Tenants.Name/tenancy.Users.DisplayName rows TestSupport.CreateTestTenantAsync seeds
    /// - never a raw GUID, and never another identity's data.
    /// </summary>
    [Fact]
    public async Task Me_SignedInCaller_ReturnsOwnRealTenantNameAndDisplayName()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var client = _factory.CreateClient();
        var token = await IssueTokenAsync(client, userId, tenantId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/api/v1/session/me");

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<SessionProfileHttpResponse>();
        Assert.Equal($"WebApiGatewayTests {tenantId:N}", body!.TenantName);
        Assert.Equal("WebApiGateway Test Author", body.UserDisplayName);
    }

    /// <summary>
    /// Proves there is no way to make this endpoint return another tenant's/user's data: a token
    /// minted for tenant A + user A resolves ONLY tenant A's name and user A's display name, even
    /// though a second, real tenant B + user B exist in the same database at the same time - the
    /// endpoint takes no tenant/user id from the caller at all (no route/query parameter exists
    /// for either), so there is nothing a malicious caller could even attempt to override.
    /// </summary>
    [Fact]
    public async Task Me_TwoDifferentRealIdentities_EachSeesOnlyItsOwnData_NeverTheOthers()
    {
        var (tenantA, userA) = await TestSupport.CreateTestTenantAsync();
        var (tenantB, userB) = await TestSupport.CreateTestTenantAsync();

        var client = _factory.CreateClient();

        var tokenA = await IssueTokenAsync(client, userA, tenantA);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var responseA = await client.GetAsync("/api/v1/session/me");
        responseA.EnsureSuccessStatusCode();
        var bodyA = await responseA.Content.ReadFromJsonAsync<SessionProfileHttpResponse>();

        var tokenB = await IssueTokenAsync(client, userB, tenantB);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        var responseB = await client.GetAsync("/api/v1/session/me");
        responseB.EnsureSuccessStatusCode();
        var bodyB = await responseB.Content.ReadFromJsonAsync<SessionProfileHttpResponse>();

        Assert.Equal($"WebApiGatewayTests {tenantA:N}", bodyA!.TenantName);
        Assert.Equal($"WebApiGatewayTests {tenantB:N}", bodyB!.TenantName);
        Assert.NotEqual(bodyA.TenantName, bodyB.TenantName);
    }

    /// <summary>Verifies an authenticated caller whose "sub" claim does not correspond to any real tenancy.Users row still gets a clean 200 with a null display name (not a 500) - an honest partial result, per SessionController.Me's own doc comment, since the real tenant row is still resolvable even when the user row is not.</summary>
    [Fact]
    public async Task Me_UserIdNotInDatabase_Returns200_WithNullDisplayName_RealTenantNameStillResolved()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();
        var nonexistentUserId = Guid.NewGuid();

        var client = _factory.CreateClient();
        var token = await IssueTokenAsync(client, nonexistentUserId, tenantId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/api/v1/session/me");

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<SessionProfileHttpResponse>();
        Assert.Equal($"WebApiGatewayTests {tenantId:N}", body!.TenantName);
        Assert.Null(body.UserDisplayName);
    }
}
