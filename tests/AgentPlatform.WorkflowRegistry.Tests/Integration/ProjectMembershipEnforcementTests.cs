// File: ProjectMembershipEnforcementTests.cs
// build-admin-users: Registry route families under the project-membership rule, through the real Registry host,
// real JWT validation, real personas and the REAL SqlProjectAccessPolicy over real SQL (no fakes). One throwaway
// tenant, two projects: project A has an Author, an Approver and a Project Owner as members; project B has none.
// For every workflow/version route family (read, author, trigger admin, promote, rollback, delete, release
// overview, workflow list): a member is allowed, a non-member gets the same empty 404 a missing workflow gets, a
// tenant Admin without membership is allowed, lists exclude non-member projects, and a workflow with no
// project is unchanged. The webhook route (a trigger firing, authenticated by its own secret, no user) is not
// membership-gated and is covered by its own trigger tests.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Membership enforcement over the real Registry host; see this file's header.</summary>
public sealed class ProjectMembershipEnforcementTests : IClassFixture<PermissionEnforcementIntegrationTests.RegistryFactory>, IAsyncLifetime
{
    private readonly PermissionEnforcementIntegrationTests.RegistryFactory _factory;
    private readonly Dictionary<string, Guid> _user = new();
    private Guid _tenantId;
    private Guid _projectA;
    private Guid _projectB;
    private Guid _wfA;
    private Guid _wfB;
    private Guid _wfNone;
    private Guid _versionA;
    private Guid _versionB;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Registry host.</param>
    public ProjectMembershipEnforcementTests(PermissionEnforcementIntegrationTests.RegistryFactory factory) => _factory = factory;

    /// <summary>Seeds the tenant, users (Admin, Author, Approver, Project Owner, Viewer), projects, members, workflows and one draft per project workflow.</summary>
    public async Task InitializeAsync()
    {
        _tenantId = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US'); INSERT INTO tenancy.TenantQuotas (TenantId) VALUES (@T);",
            ("@T", _tenantId), ("@N", $"RegistryMember {_tenantId:N}"));
        foreach (var persona in new[] { "Admin", "Author", "Approver", "Project Owner", "Viewer" })
        {
            _user[persona] = await CreateUserAsync(persona);
        }

        _projectA = await NewProjectAsync("A");
        _projectB = await NewProjectAsync("B");
        foreach (var persona in new[] { "Author", "Approver", "Project Owner", "Viewer" })
        {
            await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
                ("@P", _projectA), ("@U", _user[persona]), ("@T", _tenantId), ("@R", persona));
        }

        _wfA = await NewWorkflowAsync(_projectA);
        _wfB = await NewWorkflowAsync(_projectB);
        _wfNone = await NewWorkflowAsync(null);
        _versionA = await NewDraftAsync(_wfA);
        _versionB = await NewDraftAsync(_wfB);
        await NewDraftAsync(_wfNone);
    }

    /// <summary>Nothing to clean up (throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Read routes: member 200, no-project workflow 200, Admin without membership 200, non-member the same empty 404 as a missing workflow.</summary>
    [Theory]
    [InlineData("/api/v1/workflows/{0}")]
    [InlineData("/api/v1/workflows/{0}/versions")]
    [InlineData("/api/v1/workflows/{0}/versions/head")]
    [InlineData("/api/v1/workflows/{0}/versions/draft")]
    [InlineData("/api/v1/workflows/{0}/promotions")]
    [InlineData("/api/v1/workflows/{0}/triggers")]
    public async Task WorkflowReads_MemberAllowed_NonMemberSameAs404_AdminAllowed_NullProjectUnchanged(string template)
    {
        Assert.Equal(HttpStatusCode.OK, await StatusAsync("Author", HttpMethod.Get, string.Format(template, _wfA)));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync("Author", HttpMethod.Get, string.Format(template, _wfNone)));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync("Admin", HttpMethod.Get, string.Format(template, _wfB)));
        await AssertHiddenSameAsMissingAsync("Author", HttpMethod.Get, template, _wfB);
    }

    /// <summary>Version routes addressed by version id: member 200, non-member the same 404 as a missing workflow.</summary>
    [Fact]
    public async Task VersionRoutes_ByVersionId_FollowTheWorkflowsProject()
    {
        Assert.Equal(HttpStatusCode.OK, await StatusAsync("Author", HttpMethod.Get, $"/api/v1/workflows/{_wfA}/versions/{_versionA}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync("Admin", HttpMethod.Get, $"/api/v1/workflows/{_wfB}/versions/{_versionB}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Get, $"/api/v1/workflows/{_wfB}/versions/{_versionB}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Get, $"/api/v1/workflows/{_wfB}/versions/{_versionB}/promotion-check"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Post, $"/api/v1/workflows/{_wfB}/versions/{_versionB}/restore"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Project Owner", HttpMethod.Post, $"/api/v1/workflows/versions/{_versionB}/promote", new { environment = "Dev" }));
    }

    /// <summary>Write routes on a hidden workflow (update, delete, save draft, trigger create, rollback) are the same 404 as a missing workflow and change nothing; a member's save-draft succeeds.</summary>
    [Fact]
    public async Task WorkflowWrites_NonMember_SameAs404_NothingPersisted()
    {
        var graph = ValidGraph;
        var before = await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowVersions WHERE WorkflowId = @W", ("@W", _wfB));

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{_wfB}", new { name = "renamed-" + Guid.NewGuid().ToString("N"), description = "x" }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Post, $"/api/v1/workflows/{_wfB}/versions/draft", graph));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Post, $"/api/v1/workflows/{_wfB}/triggers", new { triggerType = "Cron", configJson = "{}" }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Project Owner", HttpMethod.Post, $"/api/v1/workflows/{_wfB}/rollback", new { environment = "Dev" }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Delete, $"/api/v1/workflows/{_wfB}"));

        Assert.Equal(before, await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowVersions WHERE WorkflowId = @W", ("@W", _wfB)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM registry.WorkflowDefinitions WHERE WorkflowId = @W AND DeletedAt IS NOT NULL", ("@W", _wfB)));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync("Author", HttpMethod.Post, $"/api/v1/workflows/{_wfA}/versions/draft", graph));
    }

    /// <summary>The workflow list and the release overview are filtered in the query: a member sees A plus no-project, an Admin sees all, a non-member project is excluded.</summary>
    [Fact]
    public async Task WorkflowList_AndReleaseOverview_ExcludeNonMemberProjects()
    {
        var member = await WorkflowIdsAsync("Author", "/api/v1/workflows");
        Assert.Contains(_wfA, member);
        Assert.Contains(_wfNone, member);
        Assert.DoesNotContain(_wfB, member);
        Assert.True(new[] { _wfA, _wfB, _wfNone }.All((await WorkflowIdsAsync("Admin", "/api/v1/workflows")).Contains));
        Assert.Empty(await WorkflowIdsAsync("Author", $"/api/v1/workflows?projectId={_projectB}"));

        var overview = await WorkflowIdsAsync("Author", "/api/v1/workflows/release-overview");
        Assert.Contains(_wfA, overview);
        Assert.DoesNotContain(_wfB, overview);
        Assert.Contains(_wfB, await WorkflowIdsAsync("Admin", "/api/v1/workflows/release-overview"));
    }

    /// <summary>Creating a workflow into a hidden project is the same empty 404 as into a missing project; into a member project (and for an Admin anywhere) it succeeds; no project is unchanged.</summary>
    [Fact]
    public async Task WorkflowCreate_IntoHiddenProject_SameAs404()
    {
        string Name() => "created-" + Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = Name(), projectId = _projectB }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = Name(), projectId = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.Created, await StatusAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = Name(), projectId = _projectA }));
        Assert.Equal(HttpStatusCode.Created, await StatusAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = Name() }));
        Assert.Equal(HttpStatusCode.Created, await StatusAsync("Admin", HttpMethod.Post, "/api/v1/workflows", new { name = Name(), projectId = _projectB }));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Asserts a hidden workflow answers with the same status and body as a random missing one.</summary>
    private async Task AssertHiddenSameAsMissingAsync(string persona, HttpMethod method, string template, Guid hiddenWorkflow)
    {
        var (hiddenStatus, hiddenBody) = await SendAsync(persona, method, string.Format(template, hiddenWorkflow), null);
        var (missingStatus, missingBody) = await SendAsync(persona, method, string.Format(template, Guid.NewGuid()), null);
        Assert.Equal(HttpStatusCode.NotFound, hiddenStatus);
        Assert.Equal(missingStatus, hiddenStatus);
        Assert.Equal(missingBody, hiddenBody);
    }

    /// <summary>Sends a request as a persona and returns the status.</summary>
    private async Task<HttpStatusCode> StatusAsync(string persona, HttpMethod method, string path, object? body = null) =>
        (await SendAsync(persona, method, path, body)).Status;

    /// <summary>Sends a request as a persona and returns status and body text.</summary>
    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string persona, HttpMethod method, string path, object? body)
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MintToken(_user[persona]));
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The workflow ids a list route returns for a persona.</summary>
    private async Task<List<Guid>> WorkflowIdsAsync(string persona, string path)
    {
        var (status, body) = await SendAsync(persona, HttpMethod.Get, path, null);
        Assert.Equal(HttpStatusCode.OK, status);
        var root = JsonDocument.Parse(body).RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("items");
        return items.EnumerateArray().Select(i => i.GetProperty("workflowId").GetGuid()).ToList();
    }

    /// <summary>Mints an identity-only token signed with the host's own key.</summary>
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

    /// <summary>Executes a parameterized statement.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a scalar count query.</summary>
    private static async Task<int> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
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

    /// <summary>Creates a tenant member holding the persona.</summary>
    private async Task<Guid> CreateUserAsync(string persona)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, @D); INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T, @U); INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @T, @U, RoleId FROM tenancy.Roles WHERE Name = @P;",
            ("@U", id), ("@E", $"{id:N}@registry.member.tests.local"), ("@S", $"registry-member-{id:N}"), ("@D", $"Member {persona}"), ("@T", _tenantId), ("@P", persona));
        return id;
    }

    /// <summary>Inserts an active project.</summary>
    private async Task<Guid> NewProjectAsync(string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _tenantId), ("@N", $"{label}-{id:N}"), ("@U", _user["Admin"]));
        return id;
    }

    /// <summary>Inserts a workflow definition (project optional).</summary>
    private async Task<Guid> NewWorkflowAsync(Guid? projectId)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", id), ("@T", _tenantId), ("@N", $"mem-{id:N}"), ("@U", _user["Admin"]), ("@P", projectId));
        return id;
    }

    /// <summary>Saves a valid draft version for a workflow through the API (as the Admin), so the stored graph is well-formed.</summary>
    private async Task<Guid> NewDraftAsync(Guid workflowId)
    {
        var (status, body) = await SendAsync("Admin", HttpMethod.Post, $"/api/v1/workflows/{workflowId}/versions/draft", ValidGraph);
        Assert.Equal(HttpStatusCode.OK, status);
        return JsonDocument.Parse(body).RootElement.GetProperty("workflowVersionId").GetGuid();
    }

    /// <summary>A minimal valid workflow graph.</summary>
    private static readonly object ValidGraph = new
    {
        authorId = Guid.Empty,
        startNodeId = "start",
        nodes = new[] { new { nodeId = "start", nodeType = "terminal", displayName = "Start", properties = new Dictionary<string, string>() } },
        edges = Array.Empty<object>(),
    };
}
