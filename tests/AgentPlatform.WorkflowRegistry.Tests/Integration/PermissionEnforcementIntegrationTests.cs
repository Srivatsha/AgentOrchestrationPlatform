// File: PermissionEnforcementIntegrationTests.cs
// Real HTTP tests for build-permission-enforcement against the Registry's actual host
// (WebApplicationFactory<Program>): real JWT bearer validation, real tenant resolution, the real
// RegistryPermissionHandler over the real EfPermissionChecker, and the real SQL Server personas
// (tenancy.TenantUserRoles / RolePermissions). Tokens carry identity only (sub, tenant_id); authority
// comes from the persona rows each test seeds.
//
// Covers: every Registry route (enumerated from the host's own EndpointDataSource, so a newly added
// route without a policy fails) against an allowed and a refused persona; a Viewer refused on
// save-draft, promote, rollback, delete and trigger changes with nothing persisted; a persona change
// taking effect on the next request with the same token; maker-checker still applying to a permitted
// promoter; and author/creator being taken from the validated caller only.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Persona-based permission enforcement over the real Registry host - see this file's own header.</summary>
public sealed class PermissionEnforcementIntegrationTests : IClassFixture<PermissionEnforcementIntegrationTests.RegistryFactory>, IAsyncLifetime
{
    private const string None = "None";
    private static readonly string[] AllPersonas = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };

    /// <summary>Boots the real Registry host against the test database.</summary>
    public sealed class RegistryFactory : WebApplicationFactory<Program>
    {
        /// <summary>Points both connection strings the host reads at the test database.</summary>
        /// <param name="builder">The web host builder.</param>
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // The host reads its connection strings eagerly in Program, before test-supplied configuration is
            // applied, and its Development appsettings name the shared development database; environment
            // variables are added after that file, so this is what points the host at the test database.
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "ApprovalsHitl", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                ["ConnectionStrings:Tenancy"] = TestSupport.ConnectionString,
            }));
        }
    }

    private readonly RegistryFactory _factory;
    private Guid _tenantId;
    private readonly Dictionary<string, Guid> _user = new();
    private Guid _workflowId;
    private Guid _adminDraftVersionId;

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real Registry host.</param>
    public PermissionEnforcementIntegrationTests(RegistryFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Seeds a throwaway tenant, one user per persona plus one with none, and a workflow with an Admin-authored draft.</summary>
    public async Task InitializeAsync()
    {
        _tenantId = Guid.NewGuid();
        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US'); INSERT INTO tenancy.TenantQuotas (TenantId) VALUES (@T);",
                ("@T", _tenantId), ("@N", $"RegistryPerm {_tenantId:N}"));
        }

        foreach (var persona in AllPersonas.Append(None))
        {
            _user[persona] = await CreateUserAsync(persona == None ? null : persona);
        }

        using var admin = await ClientForAsync("Admin");
        var created = await admin.PostAsJsonAsync("/api/v1/workflows", new { name = $"perm-{Guid.NewGuid():N}", createdBy = _user["Viewer"] });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        _workflowId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("workflowId").GetGuid();
        _adminDraftVersionId = await SaveDraftAsync(admin, _workflowId, authorIdInBody: _user["Viewer"]);
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    // ---- helpers -------------------------------------------------------------------------------

    private static async Task ExecuteAsync(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<Guid> CreateUserAsync(string? persona)
    {
        var userId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection,
            "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, @D); INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T, @U);",
            ("@U", userId), ("@E", $"{userId:N}@registry.perm.tests.local"), ("@S", $"registry-perm-{userId:N}"), ("@D", $"Perm {persona ?? "None"}"), ("@T", _tenantId));
        if (persona is not null)
        {
            await GrantAsync(userId, persona);
        }

        return userId;
    }

    /// <summary>Replaces the user's persona in the test tenant (the persona change under test).</summary>
    private async Task GrantAsync(Guid userId, string persona)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection,
            "DELETE FROM tenancy.TenantUserRoles WHERE TenantId = @T AND UserId = @U; INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @T, @U, RoleId FROM tenancy.Roles WHERE Name = @P;",
            ("@T", _tenantId), ("@U", userId), ("@P", persona));
    }

    /// <summary>Mints an identity-only token (sub + tenant_id) signed with the host's own configured key.</summary>
    private string MintToken(Guid userId)
    {
        var config = _factory.Services.GetRequiredService<IConfiguration>();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:SigningKeyBase64"]!));
        var token = new JwtSecurityToken(
            issuer: config["Jwt:Issuer"] ?? "https://webapi-gateway.local.agentplatform",
            audience: config["Jwt:Audience"] ?? "agentplatform-console",
            claims: new[] { new Claim("sub", userId.ToString()), new Claim("tenant_id", _tenantId.ToString()) },
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private Task<HttpClient> ClientForAsync(string? persona)
    {
        var client = _factory.CreateClient();
        if (persona is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MintToken(_user[persona]));
        }

        return Task.FromResult(client);
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static object Graph(Guid? authorIdInBody = null) => new
    {
        authorId = authorIdInBody ?? Guid.Empty,
        startNodeId = "start",
        nodes = new[] { new { nodeId = "start", nodeType = "terminal", displayName = "Start", properties = new Dictionary<string, string>() } },
        edges = Array.Empty<object>(),
    };

    private static async Task<Guid> SaveDraftAsync(HttpClient client, Guid workflowId, Guid? authorIdInBody = null)
    {
        var response = await client.PostAsync($"/api/v1/workflows/{workflowId}/versions/draft", Json(Graph(authorIdInBody)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("workflowVersionId").GetGuid();
    }

    private async Task<int> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    // ---- route matrix --------------------------------------------------------------------------

    /// <summary>One protected route: method, path with {wf}/{ver}/{trg} placeholders, the permission it needs, and its body.</summary>
    public static IEnumerable<object[]> Routes()
    {
        const string v = "workflows.view", a = "workflows.author", p = "workflows.promote";
        yield return new object[] { "GET", "/api/v1/workflows", v };
        yield return new object[] { "POST", "/api/v1/workflows", a };
        yield return new object[] { "GET", "/api/v1/workflows/release-overview", v };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}", v };
        yield return new object[] { "PUT", "/api/v1/workflows/{wf}", a };
        yield return new object[] { "DELETE", "/api/v1/workflows/{wf}", a };
        yield return new object[] { "POST", "/api/v1/workflows/{wf}/versions/draft", a };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/versions/draft", v };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/promoted?environment=Dev", v };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/versions", v };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/versions/head", v };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/versions/{ver}", v };
        yield return new object[] { "POST", "/api/v1/workflows/{wf}/versions/{ver}/restore", a };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/promotions", v };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/versions/{ver}/promotion-check", v };
        yield return new object[] { "POST", "/api/v1/workflows/versions/{ver}/promote", p };
        yield return new object[] { "POST", "/api/v1/workflows/{wf}/rollback", p };
        yield return new object[] { "GET", "/api/v1/workflows/{wf}/triggers", v };
        yield return new object[] { "POST", "/api/v1/workflows/{wf}/triggers", a };
        yield return new object[] { "PUT", "/api/v1/workflows/{wf}/triggers/{trg}/enabled", a };
        yield return new object[] { "PUT", "/api/v1/workflows/{wf}/triggers/{trg}", a };
        yield return new object[] { "DELETE", "/api/v1/workflows/{wf}/triggers/{trg}", a };
    }

    private static string[] Holders(string permission) => permission switch
    {
        "workflows.view" => new[] { "Admin", "Project Owner", "Author", "Approver", "Viewer" },
        "workflows.author" => new[] { "Admin", "Project Owner", "Author" },
        "workflows.promote" => new[] { "Admin", "Project Owner", "Approver" },
        _ => throw new ArgumentOutOfRangeException(nameof(permission)),
    };

    /// <summary>Sends the route with random ids (so an admitted caller reaches the handler and gets a 404 or 4xx, never touching real data).</summary>
    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string template)
    {
        var path = template.Replace("{wf}", Guid.NewGuid().ToString()).Replace("{ver}", Guid.NewGuid().ToString()).Replace("{trg}", Guid.NewGuid().ToString());
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            object body = template switch
            {
                "/api/v1/workflows" => new { name = $"matrix-{Guid.NewGuid():N}" },
                var t when t.EndsWith("/versions/draft", StringComparison.Ordinal) => Graph(),
                var t when t.EndsWith("/promote", StringComparison.Ordinal) || t.EndsWith("/rollback", StringComparison.Ordinal) => new { environment = "Dev" },
                var t when t.EndsWith("/triggers", StringComparison.Ordinal) => new { type = "Cron", cronExpression = "0 3 * * *" },
                var t when t.EndsWith("/enabled", StringComparison.Ordinal) => new { enabled = true },
                var t when t.EndsWith("/triggers/{trg}", StringComparison.Ordinal) => new { maxConcurrency = 1 },
                var t when t.EndsWith("/restore", StringComparison.Ordinal) => new { },
                _ => new { name = $"matrix-{Guid.NewGuid():N}" },
            };
            request.Content = Json(body);
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>No token: 401 on every protected route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string template, string permission)
    {
        _ = permission;
        using var client = await ClientForAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, template));
    }

    /// <summary>Every persona that lacks the route's permission (including a member with no persona) is refused with 403.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task PersonasWithoutThePermission_Are403(string method, string template, string permission)
    {
        foreach (var persona in AllPersonas.Append(None).Except(Holders(permission)))
        {
            using var client = await ClientForAsync(persona);
            Assert.True(HttpStatusCode.Forbidden == await SendAsync(client, method, template), $"{persona} on {method} {template}");
        }
    }

    /// <summary>Every persona that holds the route's permission passes authorization (anything but 401 or 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task PersonasWithThePermission_ReachTheHandler(string method, string template, string permission)
    {
        foreach (var persona in Holders(permission))
        {
            using var client = await ClientForAsync(persona);
            var status = await SendAsync(client, method, template);
            Assert.True(status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden), $"{persona} on {method} {template} got {(int)status}");
        }
    }

    /// <summary>The matrix above must cover every route the host really maps; the webhook is the only route without a policy.</summary>
    [Fact]
    public void EveryMappedRoute_HasAPermissionPolicy_ExceptTheWebhook_AndTheMatrixCoversThemAll()
    {
        // The merged Platform API host also maps the Gateway and Approvals routes; this matrix owns the Registry family only
        // (api/v1/workflows and api/v1/triggers). The host-wide declaration guard is PlatformRouteEnumerationTests.
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/workflows", StringComparison.Ordinal) || e.RoutePattern.RawText.StartsWith("/api/v1/triggers", StringComparison.Ordinal))
            .ToList();
        var unprotected = endpoints.Where(e => !e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any()).Select(e => e.RoutePattern.RawText).ToList();
        Assert.Equal(new[] { "/api/v1/triggers/{triggerId:guid}/webhook" }, unprotected);

        var mapped = endpoints
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any())
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {Normalize(e.RoutePattern.RawText!)}"))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        var covered = Routes().Select(r => $"{r[0]} {Normalize(((string)r[1]).Split('?')[0])}").OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(mapped, covered);
    }

    /// <summary>Reduces route parameters to placeholders so the mapped patterns and the test templates compare equal.</summary>
    private static string Normalize(string route) => System.Text.RegularExpressions.Regex
        .Replace(route, @"\{(workflowId|versionId|triggerId)(:guid)?\}", m => m.Groups[1].Value switch { "workflowId" => "{wf}", "versionId" => "{ver}", _ => "{trg}" });

    // ---- the Viewer cannot change anything -----------------------------------------------------

    /// <summary>A Viewer is refused on save-draft, promote, rollback, delete and trigger changes, and none of them persists anything.</summary>
    [Fact]
    public async Task Viewer_IsRefusedOnSaveDraftPromoteRollbackDeleteAndTriggerChanges_AndNothingIsPersisted()
    {
        using var admin = await ClientForAsync("Admin");
        var triggerResponse = await admin.PostAsync($"/api/v1/workflows/{_workflowId}/triggers", Json(new { type = "Cron", cronExpression = "0 3 * * *" }));
        Assert.Equal(HttpStatusCode.Created, triggerResponse.StatusCode);
        var triggerId = (await triggerResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("trigger").GetProperty("triggerId").GetGuid();

        using var viewer = await ClientForAsync("Viewer");
        var versionsBefore = await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowVersions WHERE WorkflowId = @W", ("@W", _workflowId));

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/v1/workflows/{_workflowId}/versions/draft", Json(Graph()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/v1/workflows/versions/{_adminDraftVersionId}/promote", Json(new { environment = "Dev" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/v1/workflows/{_workflowId}/rollback", Json(new { environment = "Dev" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"/api/v1/workflows/{_workflowId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/v1/workflows/{_workflowId}/triggers", Json(new { type = "Webhook" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsync($"/api/v1/workflows/{_workflowId}/triggers/{triggerId}/enabled", Json(new { enabled = false }))).StatusCode);

        Assert.Equal(versionsBefore, await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowVersions WHERE WorkflowId = @W", ("@W", _workflowId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM registry.PromotionHistory WHERE WorkflowId = @W", ("@W", _workflowId)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM registry.Triggers WHERE WorkflowId = @W AND IsEnabled = 1", ("@W", _workflowId)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowDefinitions WHERE WorkflowId = @W AND DeletedAt IS NULL", ("@W", _workflowId)));

        // The same Viewer can still read.
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/workflows/{_workflowId}")).StatusCode);
    }

    // ---- persona change ------------------------------------------------------------------------

    /// <summary>A persona change applies on the next request with the SAME token: no cache survives a request and the token has no role.</summary>
    [Fact]
    public async Task PersonaChange_TakesEffectOnTheNextRequest_WithoutANewToken()
    {
        var userId = await CreateUserAsync("Viewer");
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MintToken(userId));
        var save = () => client.PostAsync($"/api/v1/workflows/{_workflowId}/versions/draft", Json(Graph()));

        Assert.Equal(HttpStatusCode.Forbidden, (await save()).StatusCode);

        await GrantAsync(userId, "Author");
        Assert.Equal(HttpStatusCode.OK, (await save()).StatusCode);

        await GrantAsync(userId, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await save()).StatusCode);
    }

    // ---- maker-checker -------------------------------------------------------------------------

    /// <summary>Maker-checker still applies to a permitted promoter: the draft's own author is refused in Staging, a different promoter succeeds.</summary>
    [Fact]
    public async Task MakerChecker_StillAppliesToAPermittedPromoter()
    {
        using var admin = await ClientForAsync("Admin");
        await PromoteAsync(admin, _adminDraftVersionId, "Dev");

        var self = await PromoteAsync(admin, _adminDraftVersionId, "Staging");
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Contains("MAKER_CHECKER", await self.Content.ReadAsStringAsync());

        using var approver = await ClientForAsync("Approver");
        var other = await PromoteAsync(approver, _adminDraftVersionId, "Staging");
        Assert.True(other.StatusCode == HttpStatusCode.NoContent, await other.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> PromoteAsync(HttpClient client, Guid versionId, string environment) =>
        client.PostAsync($"/api/v1/workflows/versions/{versionId}/promote", Json(new { environment, approverId = Guid.NewGuid() }));

    // ---- author and creator come from the caller -----------------------------------------------

    /// <summary>A client-supplied AuthorId or CreatedBy is ignored: the validated caller is recorded.</summary>
    [Fact]
    public async Task AuthorAndCreator_AreTakenOnlyFromTheValidatedCaller()
    {
        // Setup already created the workflow as Admin with createdBy = the Viewer's id in the body,
        // and saved a draft with authorId = the Viewer's id in the body.
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowDefinitions WHERE WorkflowId = @W AND CreatedBy = @U", ("@W", _workflowId), ("@U", _user["Admin"])));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowVersions WHERE WorkflowVersionId = @V AND AuthorId = @U", ("@V", _adminDraftVersionId), ("@U", _user["Admin"])));
    }

    // ---- the real checker ----------------------------------------------------------------------

    /// <summary>The seeded workflow permissions are held by exactly the personas section 20 names (real database, real EfPermissionChecker).</summary>
    [Fact]
    public async Task RealPermissionChecker_ReportsTheSeededWorkflowGrants()
    {
        using var scope = _factory.Services.CreateScope();
        var checker = scope.ServiceProvider.GetRequiredService<AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker>();
        Assert.IsType<AgentPlatform.IdentityAccess.Infrastructure.Persistence.EfPermissionChecker>(checker);

        foreach (var permission in RegistryPermissions.All)
        {
            foreach (var persona in AllPersonas.Append(None))
            {
                var expected = Holders(permission).Contains(persona);
                Assert.Equal(expected, await checker.HasPermissionAsync(_tenantId, _user[persona], permission));
            }
        }
    }
}
