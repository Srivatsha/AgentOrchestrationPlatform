// File: TenantSwitcherTests.cs
// Real-host, real-database tests for the tenant switcher: GET /api/v1/session/tenants (only the
// caller's own memberships), the dev-only POST /api/v1/dev-auth/switch-tenant (membership enforced,
// identical 404 for a non-member and an unknown tenant, new token carries the new tenant and that
// tenant's persona permissions, no membership ever created) and the dev-only GET
// /api/v1/dev-auth/users listing. A second host in the Production environment proves the dev
// endpoints do not exist outside Development.
// Tenants and users are the fixed ones of tests/Shared/FixedTestData.cs: the multi-tenant user is the fixed Test Settings Admin, made a Viewer member of
// Test Isolation for the test (both tenants locked, Settings first; the Isolation reset removes the extra membership), and the unrelated tenant is Acme Corp.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Tenant switcher endpoint tests; see this file's header.</summary>
public sealed class TenantSwitcherTests : IClassFixture<TenantSwitcherTests.DevFactory>, IClassFixture<TenantSwitcherTests.ProductionFactory>
{
    private readonly DevFactory _dev;
    private readonly ProductionFactory _production;

    /// <summary>Creates the test class over the Development and Production hosts.</summary>
    /// <param name="dev">Host in the Development environment.</param>
    /// <param name="production">Host in the Production environment.</param>
    public TenantSwitcherTests(DevFactory dev, ProductionFactory production)
    {
        _dev = dev;
        _production = production;
    }

    /// <summary>The real host in Development (the default environment).</summary>
    public sealed class DevFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) => Configure(builder, "AgentPlatformGatewayTenantSwitcherDevTests");

        /// <summary>Points the host at the test database and a private task hub / DTF schema.</summary>
        /// <param name="builder">The host builder.</param>
        /// <param name="hub">The task hub name.</param>
        internal static void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder, string hub)
        {
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                    ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                    ["DurableTask:TaskHubName"] = hub,
                    ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                    ["Gateway:Environment"] = "Dev"
                });
            });
            builder.ConfigureTestServices(services =>
                services.AddTenantResolutionStrategy<TestSupport.FixedTenantResolutionStrategy>());
        }
    }

    /// <summary>The real host in Production: appsettings.Development.json is not loaded, so the signing key is supplied here.</summary>
    public sealed class ProductionFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // Program reads the key eagerly; a Production host takes it from the vault (the same public placeholder key the Development file carries).
            AgentPlatform.Tests.Shared.LoopbackVault.Use(("auth/user-token-signing-key", "PNPKtIDIVW23TIK+jLljecZBt5OAZ5I6OrY/OYwk9Ro="));
            builder.UseEnvironment("Production");
            DevFactory.Configure(builder, "AgentPlatformGatewayTenantSwitcherProdTests");
        }
    }

    /// <summary>Issues a dev token through the existing dev issuer and returns a client carrying it.</summary>
    private static async Task<HttpClient> ClientForAsync(WebApplicationFactory<Program> factory, Guid userId, Guid tenantId)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>The fixed tenants of one test: A (the user is Admin), B (the same user is Viewer), C (an unrelated tenant), holding the Settings and Isolation locks.</summary>
    private sealed class TwoTenants : IAsyncDisposable
    {
        private readonly FixedTestData.LockScope _settings;
        private readonly FixedTestData.LockScope _isolation;

        /// <summary>Wraps the two held locks.</summary>
        /// <param name="settings">The Test Settings lock.</param>
        /// <param name="isolation">The Test Isolation lock.</param>
        public TwoTenants(FixedTestData.LockScope settings, FixedTestData.LockScope isolation)
        {
            _settings = settings;
            _isolation = isolation;
        }

        /// <summary>Tenant A: Test Settings, where the user is Admin.</summary>
        public Guid TenantA => FixedTestData.TestSettings;

        /// <summary>Tenant B: Test Isolation, where the same user is a Viewer for the test.</summary>
        public Guid TenantB => FixedTestData.TestIsolation;

        /// <summary>Tenant C: Acme Corp, where the user is no member.</summary>
        public Guid TenantC => FixedTestData.AcmeCorp;

        /// <summary>The user who belongs to A and B: the fixed Test Settings Admin.</summary>
        public Guid UserId => FixedTestData.Users.SettingsAdmin;

        /// <summary>Releases both locks (each reset removes the extra membership), Isolation first.</summary>
        /// <returns>A task that completes when both are released.</returns>
        public async ValueTask DisposeAsync()
        {
            try
            {
                await _isolation.DisposeAsync();
            }
            finally
            {
                await _settings.DisposeAsync();
            }
        }
    }

    /// <summary>Locks Test Settings then Test Isolation (always in that order) and makes the Settings Admin a Viewer member of Isolation.</summary>
    /// <returns>The held tenants; dispose it (await using) at the end of the test.</returns>
    /// <remarks>Steps: 1. Lock Settings, then Isolation. 2. Insert the membership and the Viewer persona grant (looked up by name) for the Settings Admin in Isolation.</remarks>
    private static async Task<TwoTenants> TwoTenantUserAsync()
    {
        var settings = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        var isolation = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        var tenants = new TwoTenants(settings, isolation);
        try
        {
            await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
                INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt) VALUES (@T, @U, SYSUTCDATETIME());
                INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @T, @U, RoleId FROM tenancy.Roles WHERE Name = 'Viewer';
                IF @@ROWCOUNT <> 1 THROW 50000, 'Unknown persona.', 1;";
            command.Parameters.AddWithValue("@T", tenants.TenantB);
            command.Parameters.AddWithValue("@U", tenants.UserId);
            await command.ExecuteNonQueryAsync();
            return tenants;
        }
        catch
        {
            await tenants.DisposeAsync();
            throw;
        }
    }

    /// <summary>Reads a client's permission codes from /session/me.</summary>
    private static async Task<IReadOnlyList<string>> PermissionCodesAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/session/me");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SessionProfileHttpResponse>())!.PermissionCodes;
    }

    /// <summary>A member switch yields a token for the new tenant whose permissions are that tenant's persona's.</summary>
    [Fact]
    public async Task Switch_ToMemberTenant_IssuesTokenForNewTenantWithNewTenantsPermissions()
    {
        await using var tenants = await TwoTenantUserAsync();
        var (tenantA, tenantB, userId) = (tenants.TenantA, tenants.TenantB, tenants.UserId);
        var client = await ClientForAsync(_dev, userId, tenantA);
        var adminCodes = await PermissionCodesAsync(client);

        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(tenantB));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.Equal(tenantB.ToString(), jwt.Claims.Single(c => c.Type == "tenant_id").Value);
        Assert.Equal(userId.ToString(), jwt.Subject);

        var switched = _dev.CreateClient();
        switched.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var viewerCodes = await PermissionCodesAsync(switched);
        var expectedViewer = await PersonaCodesAsync("Viewer");
        Assert.Equal(expectedViewer, viewerCodes);
        Assert.NotEqual(adminCodes, viewerCodes);
    }

    /// <summary>A non-member tenant and an unknown tenant get the identical 404, and no membership is created.</summary>
    [Fact]
    public async Task Switch_ToNonMemberOrUnknownTenant_IsIdentical404_AndCreatesNoMembership()
    {
        await using var tenants = await TwoTenantUserAsync();
        var (tenantA, tenantC, userId) = (tenants.TenantA, tenants.TenantC, tenants.UserId);
        var client = await ClientForAsync(_dev, userId, tenantA);

        var nonMember = await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(tenantC));
        var unknown = await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, nonMember.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        // The framework's ProblemDetails body carries a per-request traceId; every other field must match.
        Assert.Equal(await WithoutTraceIdAsync(unknown), await WithoutTraceIdAsync(nonMember));
        Assert.Equal(unknown.Content.Headers.ContentType?.ToString(), nonMember.Content.Headers.ContentType?.ToString());
        var memberships = await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM tenancy.TenantUsers WHERE UserId = @U AND TenantId = @T;", ("@U", userId), ("@T", tenantC));
        Assert.Equal(0, memberships);
    }

    /// <summary>The switch requires a valid bearer token: none gives 401, never a token.</summary>
    [Fact]
    public async Task Switch_WithoutToken_Returns401()
    {
        await using var tenants = await TwoTenantUserAsync();
        var tenantB = tenants.TenantB;

        var response = await _dev.CreateClient().PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(tenantB));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>GET /session/tenants lists exactly the caller's memberships with their personas, marking the current one.</summary>
    [Fact]
    public async Task SessionTenants_ReturnsOnlyCallersMemberships()
    {
        await using var tenants = await TwoTenantUserAsync();
        var (tenantA, tenantB, tenantC, userId) = (tenants.TenantA, tenants.TenantB, tenants.TenantC, tenants.UserId);
        var otherUser = FixedTestData.Users.AcmeAdmin;
        var client = await ClientForAsync(_dev, userId, tenantA);

        var response = await client.GetAsync("/api/v1/session/tenants");

        response.EnsureSuccessStatusCode();
        var body = (await response.Content.ReadFromJsonAsync<SessionTenantsHttpResponse>())!;
        Assert.Equal(new[] { tenantA, tenantB }.OrderBy(i => i).ToArray(), body.Tenants.Select(t => t.TenantId).OrderBy(i => i).ToArray());
        Assert.DoesNotContain(body.Tenants, t => t.TenantId == tenantC);
        Assert.Equal(new[] { "Admin" }, body.Tenants.Single(t => t.TenantId == tenantA).Personas);
        Assert.Equal(new[] { "Viewer" }, body.Tenants.Single(t => t.TenantId == tenantB).Personas);
        Assert.True(body.Tenants.Single(t => t.TenantId == tenantA).IsCurrent);
        Assert.False(body.Tenants.Single(t => t.TenantId == tenantB).IsCurrent);

        // The other user's own call shows only tenant C, never the first user's tenants.
        var otherClient = await ClientForAsync(_dev, otherUser, tenantC);
        var other = (await (await otherClient.GetAsync("/api/v1/session/tenants")).Content.ReadFromJsonAsync<SessionTenantsHttpResponse>())!;
        Assert.Equal(new[] { tenantC }, other.Tenants.Select(t => t.TenantId).ToArray());
    }

    /// <summary>GET /session/tenants without a token is 401.</summary>
    [Fact]
    public async Task SessionTenants_NoToken_Returns401()
    {
        var response = await _dev.CreateClient().GetAsync("/api/v1/session/tenants");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// The dev listing (no search) returns the dev seed tenants' members with their tenants, and does not list a user who
    /// belongs only to non-seed tenants (the listing must not scan a huge user table).
    /// </summary>
    [Fact]
    public async Task DevUsers_NoSearch_ListsSeedTenantMembersOnly()
    {
        await using var tenants = await TwoTenantUserAsync();
        var userId = tenants.UserId;
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP (1) UserId FROM tenancy.TenantUsers WHERE TenantId = '11111111-1111-1111-1111-111111111111' ORDER BY UserId;";
        var seedUserId = (Guid)(await command.ExecuteScalarAsync())!;

        var response = await _dev.CreateClient().GetAsync("/api/v1/dev-auth/users");

        response.EnsureSuccessStatusCode();
        var body = (await response.Content.ReadFromJsonAsync<DevUsersHttpResponse>())!;
        Assert.Contains(body.Users, u => u.UserId == seedUserId);
        Assert.DoesNotContain(body.Users, u => u.UserId == userId);
        Assert.All(body.Users, u => Assert.NotEmpty(u.Tenants));
    }

    /// <summary>A search by email prefix finds a non-seed user with all of that user's tenants by name.</summary>
    [Fact]
    public async Task DevUsers_WithSearch_FindsNonSeedUserWithTheirTenants()
    {
        await using var tenants = await TwoTenantUserAsync();
        var (tenantA, tenantB, userId) = (tenants.TenantA, tenants.TenantB, tenants.UserId);
        var email = "fixed-settings-admin@";

        var response = await _dev.CreateClient().GetAsync($"/api/v1/dev-auth/users?search={Uri.EscapeDataString(email)}");

        response.EnsureSuccessStatusCode();
        var body = (await response.Content.ReadFromJsonAsync<DevUsersHttpResponse>())!;
        var user = body.Users.Single(u => u.UserId == userId);
        Assert.Equal("Test Settings Admin", user.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(user.Email));
        Assert.Equal(new[] { tenantA, tenantB }.OrderBy(i => i).ToArray(), user.Tenants.Select(t => t.TenantId).OrderBy(i => i).ToArray());
        Assert.All(user.Tenants, t => Assert.StartsWith("Test ", t.TenantName));
    }

    /// <summary>Outside Development neither dev endpoint exists (404), even with a valid token for the switch.</summary>
    [Fact]
    public async Task DevEndpoints_OutsideDevelopment_DoNotExist()
    {
        await using var tenants = await TwoTenantUserAsync();
        var (tenantB, userId) = (tenants.TenantB, tenants.UserId);
        var client = _production.CreateClient();

        var listing = await client.GetAsync("/api/v1/dev-auth/users");
        var anonymousSwitch = await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(tenantB));
        var issuer = new AgentPlatform.WebApiGateway.Api.Auth.DevTokenIssuer(Microsoft.Extensions.Options.Options.Create(
            new AgentPlatform.WebApiGateway.Api.Auth.JwtOptions { SigningKeyBase64 = "PNPKtIDIVW23TIK+jLljecZBt5OAZ5I6OrY/OYwk9Ro=" }));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.IssueToken(userId, tenantB).Token);
        var authenticatedSwitch = await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(tenantB));

        Assert.Equal(HttpStatusCode.NotFound, listing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, anonymousSwitch.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, authenticatedSwitch.StatusCode);
    }

    /// <summary>Reads a ProblemDetails body and drops its per-request traceId so two responses can be compared.</summary>
    private static async Task<string> WithoutTraceIdAsync(HttpResponseMessage response)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    /// <summary>Reads a persona's permission codes straight from the database, ordered ordinally like the session endpoint.</summary>
    private static async Task<IReadOnlyList<string>> PersonaCodesAsync(string persona)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT p.Code FROM tenancy.RolePermissions rp
            JOIN tenancy.Roles r ON r.RoleId = rp.RoleId JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
            WHERE r.Name = @Persona;";
        command.Parameters.AddWithValue("@Persona", persona);
        var codes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            codes.Add(reader.GetString(0));
        }

        return codes.OrderBy(c => c, StringComparer.Ordinal).ToList();
    }
}
