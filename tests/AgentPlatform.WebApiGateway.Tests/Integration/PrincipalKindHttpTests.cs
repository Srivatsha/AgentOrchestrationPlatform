// File: PrincipalKindHttpTests.cs
// The caller-kind and service-permission guarantees of the Platform API (build-platform-api-consolidation), over HTTP against
// the REAL host, real JWT validation (user scheme and the asymmetric service scheme), the real principal resolution and the
// real database (personas, tenancy.ServiceAccounts, tenancy.ServiceAccountPermissions):
//   - a user token is refused (403) on EVERY internal route, and a service token on EVERY person route (the routes are
//     enumerated from the host's EndpointDataSource, never hand-picked);
//   - a service account can do only what its permission set allows: agent-runner cannot start a run, trigger-scheduler cannot
//     create approval tasks, and an unregistered, permission-less or inactive account is refused;
//   - a forged service token, one signed with the user's symmetric key, one signed with a different RSA key, an unsigned
//     (alg none) token, an expired token and one without a tenant are all refused with 401.
// The service key pair is generated when the tests start (nothing private is committed); the host is given only the public key.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

using AgentPlatform.IdentityAccess.Application.Models;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

using Xunit;

/// <summary>Principal-kind and service-permission tests over HTTP - see this file's header.</summary>
public sealed class PrincipalKindHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>
{
    private const string ServiceIssuer = "agentplatform-agent-runner";
    private const string ServiceAudience = "agentplatform-platform-api-internal";
    private const string CreateRoute = "/internal/v1/approval-tasks";
    private const string CancelRoute = "/internal/v1/approval-tasks/cancel-for-run";

    private readonly PlatformFactory _factory;

    /// <summary>Creates the class over the shared host.</summary>
    /// <param name="factory">The real Platform API host with a generated service key pair.</param>
    public PrincipalKindHttpTests(PlatformFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Platform API host trusting a freshly generated service PUBLIC key (and holding no private key).</summary>
    public sealed class PlatformFactory : WebApplicationFactory<Program>
    {
        /// <summary>The legitimate service signing key (the "Runner" side). Generated per test run; never written to configuration.</summary>
        public static readonly RSA RunnerKey = RSA.Create(2048);

        /// <summary>An unrelated RSA key, for the "signed with a different key" case.</summary>
        public static readonly RSA OtherKey = RSA.Create(2048);

        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // Environment variables, because the host reads its connection strings and key eagerly and its Development appsettings
            // would otherwise name the shared development database and the committed dev public key.
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "ApprovalsHitl", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            Environment.SetEnvironmentVariable("ServiceAuth__PublicKeyPem", RunnerKey.ExportSubjectPublicKeyInfoPem());
            Environment.SetEnvironmentVariable("ServiceAuth__Issuer", ServiceIssuer);
            Environment.SetEnvironmentVariable("ServiceAuth__Audience", ServiceAudience);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                ["DurableTask:TaskHubName"] = "AgentPlatformGatewayHttpTests",
                ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                ["Gateway:Environment"] = "Dev",
            }));
        }
    }

    // ------------------------------------------------------------------ token minting

    private static string ServiceToken(
        string clientId = "agent-runner",
        Guid? tenantId = null,
        RSA? key = null,
        bool includeTenant = true,
        bool includeTokenUse = true,
        bool expired = false,
        string issuer = ServiceIssuer,
        string audience = ServiceAudience)
    {
        var claims = new List<Claim> { new("sub", clientId), new("client_id", clientId) };
        if (includeTenant)
        {
            claims.Add(new Claim("tenant_id", (tenantId ?? Guid.NewGuid()).ToString()));
        }

        if (includeTokenUse)
        {
            claims.Add(new Claim("token_use", "service"));
        }

        var now = DateTime.UtcNow;
        var notBefore = expired ? now.AddHours(-2) : now;
        var expires = expired ? now.AddHours(-1) : now.AddMinutes(2);
        var token = new JwtSecurityToken(
            issuer, audience, claims, notBefore, expires,
            new SigningCredentials(new RsaSecurityKey(key ?? PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>A token signed with the USER key, issuer and audience (as the user scheme would accept), optionally also claiming token_use=service.</summary>
    private string UserSchemeToken(bool claimServiceUse)
    {
        var config = _factory.Services.GetRequiredService<IConfiguration>();
        var claims = new List<Claim> { new("sub", Guid.NewGuid().ToString()), new("client_id", "agent-runner"), new("tenant_id", Guid.NewGuid().ToString()) };
        if (claimServiceUse)
        {
            claims.Add(new Claim("token_use", "service"));
        }

        var token = new JwtSecurityToken(
            config["Jwt:Issuer"], config["Jwt:Audience"], claims, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2),
            new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:SigningKeyBase64"]!)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>A token with the service issuer and audience, HS256-signed with the UTF-8 bytes of the public PEM as the secret (the classic algorithm-confusion forgery).</summary>
    private static string PublicPemHmacToken()
    {
        var secret = Encoding.UTF8.GetBytes(PlatformFactory.RunnerKey.ExportSubjectPublicKeyInfoPem());
        var token = new JwtSecurityToken(
            ServiceIssuer, ServiceAudience,
            new[] { new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", Guid.NewGuid().ToString()), new Claim("token_use", "service") },
            DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2),
            new SigningCredentials(new SymmetricSecurityKey(secret), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private string UserKeySignedServiceToken()
    {
        // A token with the service issuer, audience and claims, signed with the USER symmetric key (HS256).
        var userKey = _factory.Services.GetRequiredService<IConfiguration>()["Jwt:SigningKeyBase64"]!;
        var token = new JwtSecurityToken(
            ServiceIssuer, ServiceAudience,
            new[] { new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", Guid.NewGuid().ToString()), new Claim("token_use", "service") },
            DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2),
            new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(userKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string UnsignedServiceToken()
    {
        static string B64(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var exp = DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds();
        var payload = B64($"{{\"iss\":\"{ServiceIssuer}\",\"aud\":\"{ServiceAudience}\",\"sub\":\"agent-runner\",\"client_id\":\"agent-runner\",\"tenant_id\":\"{Guid.NewGuid()}\",\"token_use\":\"service\",\"exp\":{exp}}}");
        return $"{header}.{payload}.";
    }

    private HttpClient ClientWith(string? bearer)
    {
        var client = _factory.CreateClient();
        if (bearer is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return client;
    }

    private static HttpRequestMessage RequestFor(RouteInfo route) =>
        new(new HttpMethod(route.Method == "ANY" ? "GET" : route.Method), route.SamplePath)
        {
            Content = route.Method is "POST" or "PUT" or "PATCH" ? JsonContent.Create(new { }) : null,
        };

    private static object NewRunBody() => new { runId = Guid.NewGuid(), nodeId = "Gate", assigneeRule = "role:Approver", slaWindowMinutes = 30 };

    /// <summary>
    /// Inserts a service account holding approval-task codes. The five fixed service accounts hold credential codes only (none holds an approval-task code
    /// and none is "inactive with the code"), so the two tests below that need an approval-task account of a specific shape still insert their own, and remove
    /// it again in a finally block through the scope. This is the one remaining ServiceAccounts insert in this project (see the report of queue step 16).
    /// </summary>
    /// <param name="scope">The per-test scope that removes the rows by id.</param>
    /// <param name="clientId">The client id.</param>
    /// <param name="active">Whether the account is active.</param>
    /// <param name="permissionCodes">The permission codes to grant.</param>
    /// <returns>The new account id.</returns>
    /// <remarks>Steps: 1. Insert the account and track it. 2. Insert each grant and track the account's grants (removed before the account).</remarks>
    private static async Task<Guid> InsertServiceAccountAsync(FixedTestData.Scope scope, string clientId, bool active, params string[] permissionCodes)
    {
        var id = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        scope.Track("tenancy.ServiceAccounts", "ServiceAccountId", id);
        scope.Track("tenancy.ServiceAccountPermissions", "ServiceAccountId", id);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tenancy.ServiceAccounts (ServiceAccountId, ClientId, DisplayName, IsActive) VALUES (@Id, @Client, 'test account', @Active);";
        command.Parameters.AddWithValue("@Id", id);
        command.Parameters.AddWithValue("@Client", clientId);
        command.Parameters.AddWithValue("@Active", active);
        await command.ExecuteNonQueryAsync();
        foreach (var code in permissionCodes)
        {
            await using var grant = connection.CreateCommand();
            grant.CommandText = "INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@Id, @Code);";
            grant.Parameters.AddWithValue("@Id", id);
            grant.Parameters.AddWithValue("@Code", code);
            await grant.ExecuteNonQueryAsync();
        }

        return id;
    }

    // ------------------------------------------------------------------ kinds never cross

    /// <summary>The host maps at least one internal route (so the enumerated theory below is not vacuous).</summary>
    [Fact]
    public void TheHost_MapsInternalRoutes()
    {
        var internals = PlatformRoutes.Describe(_factory.Services).Where(r => r.Template.TrimStart('/').StartsWith("internal/v1/", StringComparison.Ordinal)).ToList();

        Assert.True(internals.Count >= 2);
        Assert.All(internals, r => Assert.Equal(PrincipalKind.Service, r.Kind));
    }

    /// <summary>A user token (even an Admin's) is refused with 403 on every internal route.</summary>
    [Fact]
    public async Task UserToken_IsRefusedOnEveryInternalRoute()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var internals = PlatformRoutes.Describe(_factory.Services).Where(r => r.Template.TrimStart('/').StartsWith("internal/v1/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(internals);

        foreach (var route in internals)
        {
            using var client = await tenant.ClientAsync(_factory, "Admin");
            using var response = await client.SendAsync(RequestFor(route));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{route.Key} answered {(int)response.StatusCode} to an Admin user token; expected 403.");
        }
    }

    /// <summary>A service token (the fully permitted agent-runner) is refused with 403 on every person route, enumerated from the host.</summary>
    [Fact]
    public async Task ServiceToken_IsRefusedOnEveryPersonRoute()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var personRoutes = PlatformRoutes.Describe(_factory.Services)
            .Where(r => !r.Anonymous && r.Kind == PrincipalKind.User)
            .ToList();
        Assert.True(personRoutes.Count > 50, "Expected the full person route surface to be enumerated.");

        foreach (var route in personRoutes)
        {
            using var client = ClientWith(ServiceToken(tenantId: tenant.TenantId));
            using var response = await client.SendAsync(RequestFor(route));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{route.Key} answered {(int)response.StatusCode} to a service token; expected 403.");
        }
    }

    /// <summary>The agent template routes (list, detail, use) are person routes in the host's route table, and a service token is refused with 403 on each.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Find the three agent-templates routes in the enumerated host routes and assert each is a person (User) route that is not anonymous.
    /// 2. Call list, detail and use with the fully permitted agent-runner service token and assert 403 each time, so no service principal can read or copy a template.
    /// </remarks>
    [Fact]
    public async Task ServiceToken_IsRefusedOnTheAgentTemplateRoutes()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var routes = PlatformRoutes.Describe(_factory.Services).Where(r => r.Template.TrimStart('/').StartsWith("api/v1/agent-templates", StringComparison.Ordinal)).ToList();
        Assert.True(routes.Count >= 3, "Expected the list, detail and use routes of agent templates.");
        Assert.All(routes, r => Assert.Equal(PrincipalKind.User, r.Kind));
        Assert.All(routes, r => Assert.False(r.Anonymous));

        using var client = ClientWith(ServiceToken(tenantId: tenant.TenantId));
        using var list = await client.GetAsync("/api/v1/agent-templates");
        using var detail = await client.GetAsync("/api/v1/agent-templates/document-extractor");
        using var use = await client.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { });
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, detail.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, use.StatusCode);
    }

    // ------------------------------------------------------------------ service permission sets

    /// <summary>agent-runner holds the approval-task codes: both internal routes are reachable (a missing run is the service's 404, not 403/401).</summary>
    [Fact]
    public async Task AgentRunner_ReachesItsInternalRoutes()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = ClientWith(ServiceToken("agent-runner", tenant.TenantId));

        using var create = await client.PostAsJsonAsync(CreateRoute, NewRunBody());
        using var cancel = await client.PostAsJsonAsync(CancelRoute, new { runId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
    }

    /// <summary>agent-runner cannot start a run (person route, and not in its set); trigger-scheduler cannot create approval tasks or cancel them.</summary>
    [Fact]
    public async Task EachServiceAccount_CanDoOnlyWhatItsSetAllows()
    {
        var tenant = await PersonaTenant.CreateAsync();

        using (var runner = ClientWith(ServiceToken("agent-runner", tenant.TenantId)))
        {
            runner.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var startRun = await runner.PostAsJsonAsync("/api/v1/runs", new { workflowId = Guid.NewGuid().ToString(), inputJson = "{}" });
            Assert.Equal(HttpStatusCode.Forbidden, startRun.StatusCode);
        }

        using var scheduler = ClientWith(ServiceToken("trigger-scheduler", tenant.TenantId));
        using var create = await scheduler.PostAsJsonAsync(CreateRoute, NewRunBody());
        using var cancel = await scheduler.PostAsJsonAsync(CancelRoute, new { runId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
    }

    /// <summary>A registered account with no permissions is refused (403), an INACTIVE account holding the code is refused (403), and an unknown client id is refused (403), all with a validly signed token.</summary>
    [Fact]
    public async Task EmptyInactiveAndUnknownServiceAccounts_AreRefused()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var noPerms = FixedTestData.ServiceAccounts.NoPermissionClientId;
        var inactive = $"it-inactive-{suffix}";
        var scope = FixedTestData.CreateScope();
        try
        {
            await InsertServiceAccountAsync(scope, inactive, active: false, "svc.approval-tasks.create", "svc.approval-tasks.cancel-for-run");

            foreach (var clientId in new[] { noPerms, inactive, $"it-unknown-{suffix}" })
            {
                using var client = ClientWith(ServiceToken(clientId, tenant.TenantId));
                using var response = await client.PostAsJsonAsync(CreateRoute, NewRunBody());
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{clientId} answered {(int)response.StatusCode}; expected 403.");
            }
        }
        finally
        {
            await scope.DisposeAsync();
        }
    }

    /// <summary>A registered, active account that DOES hold the code passes authorization (proving the set, not the token, decides).</summary>
    [Fact]
    public async Task AGrantedAccount_PassesAuthorization()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var clientId = $"it-granted-{Guid.NewGuid():N}"[..28];
        var scope = FixedTestData.CreateScope();
        try
        {
            await InsertServiceAccountAsync(scope, clientId, active: true, "svc.approval-tasks.create");

            using var client = ClientWith(ServiceToken(clientId, tenant.TenantId));
            using var create = await client.PostAsJsonAsync(CreateRoute, NewRunBody());
            using var cancel = await client.PostAsJsonAsync(CancelRoute, new { runId = Guid.NewGuid() });

            Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
        }
        finally
        {
            await scope.DisposeAsync();
        }
    }

    // ------------------------------------------------------------------ forged and mis-signed tokens

    /// <summary>No token, a token signed with the USER symmetric key, one signed with a different RSA key, an unsigned token, an expired token, a token with no tenant and one without token_use are all refused with 401.</summary>
    [Fact]
    public async Task ForgedOrMisSignedServiceTokens_AreRefusedWith401()
    {
        var config = _factory.Services.GetRequiredService<IConfiguration>();
        var userIssuer = config["Jwt:Issuer"]!;
        var userAudience = config["Jwt:Audience"]!;
        var cases = new Dictionary<string, string?>
        {
            ["no token"] = null,
            ["signed with the user symmetric key"] = UserKeySignedServiceToken(),
            ["signed with a different RSA key"] = ServiceToken(key: PlatformFactory.OtherKey),
            ["alg none"] = UnsignedServiceToken(),
            ["expired"] = ServiceToken(expired: true),
            ["no tenant claim"] = ServiceToken(includeTenant: false),
            ["no token_use claim"] = ServiceToken(includeTokenUse: false),
            ["garbage signature"] = ServiceToken()[..^8] + "AAAAAAAA",
            ["HS256 with the public PEM bytes as the secret"] = PublicPemHmacToken(),
            ["service key, aud = user audience"] = ServiceToken(audience: userAudience),
            ["service key, aud = other"] = ServiceToken(audience: "other"),
            ["service key, iss = user issuer"] = ServiceToken(issuer: userIssuer),
        };

        foreach (var (name, bearer) in cases)
        {
            using var client = ClientWith(bearer);
            using var response = await client.PostAsJsonAsync(CreateRoute, NewRunBody());
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"'{name}' answered {(int)response.StatusCode}; expected 401.");
        }
    }

    /// <summary>A validly signed service token is accepted by the service scheme (the control for the refusals above), and cannot authenticate to a user route as a user.</summary>
    [Fact]
    public async Task AValidServiceToken_IsAuthenticated_ButIsNeverAUser()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = ClientWith(ServiceToken("agent-runner", tenant.TenantId));

        using var internalCall = await client.PostAsJsonAsync(CreateRoute, NewRunBody());
        using var personCall = await client.GetAsync("/api/v1/session/me");

        Assert.NotEqual(HttpStatusCode.Unauthorized, internalCall.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, personCall.StatusCode);
    }

    /// <summary>
    /// A fully valid USER token that also carries token_use=service authenticates in the user scheme (its issuer, audience and key are the
    /// user's), so it is a 403 on an internal route (wrong caller kind), never 2xx; it can never become a service principal.
    /// </summary>
    [Fact]
    public async Task ValidUserToken_ClaimingServiceUse_IsStillAUser_AndRefusedOnInternalRoutes()
    {
        using var client = ClientWith(UserSchemeToken(claimServiceUse: true));

        using var response = await client.PostAsJsonAsync(CreateRoute, NewRunBody());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>A service-key token whose audience is the USER audience (and which is otherwise valid) never authenticates as a user on a person route: 401 or 403, never 2xx.</summary>
    [Fact]
    public async Task ServiceTokenWithUserAudience_NeverAuthenticatesAsAUserOnAPersonRoute()
    {
        var userAudience = _factory.Services.GetRequiredService<IConfiguration>()["Jwt:Audience"]!;
        using var client = ClientWith(ServiceToken(audience: userAudience));

        using var response = await client.GetAsync("/api/v1/session/me");

        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"answered {(int)response.StatusCode}; expected 401/403.");
    }

    /// <summary>The host maps exactly one project-access policy registration (the Gateway, Registry and Approvals share it).</summary>
    [Fact]
    public void TheHost_HasExactlyOneProjectAccessPolicyRegistration()
    {
        var count = 0;
        using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            count = services.Count(d => d.ServiceType == typeof(AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy));
        }));
        _ = host.Services;

        Assert.Equal(1, count);
    }
}
