// File: WorkflowNameScopeRegistryHttpTests.cs
// build-workflow-names-per-project: workflow names are unique inside a project (or among workflows with no project), not across
// the tenant. Through the real Registry host (the Platform API), real JWT validation, real personas, the REAL SqlProjectAccessPolicy
// and the real database (no fakes), with two projects of one tenant each holding a workflow of the SAME name this proves, at the HTTP layer:
//   * the same name is accepted in two projects (create and rename), and a no-project workflow may share a name with a project's one;
//   * a collision is refused only inside one project (or among no-project workflows), always as the generic 409 name_not_available
//     with the unchanged message and code, and the answer is byte-identical whether or not another project also holds the name;
//   * a member of project A only can create the name project B holds (the existence oracle is gone) and never receives B's name;
//   * the workflow list, the single-workflow read and the release overview name each project (projectName) for reachable projects only;
//   * promotion of each same-named workflow promotes that workflow's own version, and the promoted graph and the release overview
//     attribute each live version to the right workflow and project.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Per-project workflow names over the real Registry host; see this file's header.</summary>
public sealed class WorkflowNameScopeRegistryHttpTests : IClassFixture<PermissionEnforcementIntegrationTests.RegistryFactory>, IAsyncLifetime
{
    private const string GenericMessage = "That name is not available. Choose a different name.";

    private readonly PermissionEnforcementIntegrationTests.RegistryFactory _factory;
    private readonly Dictionary<string, Guid> _user = new();
    private Guid _tenantId, _projectA, _projectB;
    private string _projectAName = null!, _projectBName = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Registry host.</param>
    public WorkflowNameScopeRegistryHttpTests(PermissionEnforcementIntegrationTests.RegistryFactory factory) => _factory = factory;

    /// <summary>Seeds a throwaway tenant with Admin, Author and Project Owner users; project A has the Author and the Project Owner as members, project B has nobody.</summary>
    public async Task InitializeAsync()
    {
        _tenantId = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US'); INSERT INTO tenancy.TenantQuotas (TenantId) VALUES (@T);",
            ("@T", _tenantId), ("@N", $"RegistryNames {_tenantId:N}"));
        foreach (var persona in new[] { "Admin", "Author", "Project Owner" })
        {
            _user[persona] = await CreateUserAsync(persona);
        }

        var tag = _tenantId.ToString("N")[..8];
        _projectAName = "Finance-" + tag;
        _projectBName = "Legal-Secret-" + tag;
        _projectA = await NewProjectAsync(_projectAName);
        _projectB = await NewProjectAsync(_projectBName);
        foreach (var persona in new[] { "Author", "Project Owner" })
        {
            await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
                ("@P", _projectA), ("@U", _user[persona]), ("@T", _tenantId), ("@R", persona));
        }
    }

    /// <summary>Nothing to clean up (throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The same name is accepted in two projects and with no project; a repeat inside one scope is the generic 409.</summary>
    [Fact]
    public async Task Create_SameNameInTwoProjectsAndNoProject_Succeeds_RepeatInOneScope_Is409()
    {
        var name = "Invoice-" + Guid.NewGuid().ToString("N")[..8];

        var inA = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name, projectId = _projectA });
        var inB = await SendAsync("Admin", HttpMethod.Post, "/api/v1/workflows", new { name, projectId = _projectB });
        var none = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name });
        var againA = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name, projectId = _projectA });
        var againB = await SendAsync("Admin", HttpMethod.Post, "/api/v1/workflows", new { name, projectId = _projectB });
        var againNone = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name });

        Assert.Equal(HttpStatusCode.Created, inA.Status);
        Assert.Equal(HttpStatusCode.Created, inB.Status);
        Assert.Equal(HttpStatusCode.Created, none.Status);
        AssertGeneric409(againA, name);
        AssertGeneric409(againB, name);
        AssertGeneric409(againNone, name);
        Assert.Equal(againA.Body, againB.Body);
        Assert.Equal(againA.Body, againNone.Body);
    }

    /// <summary>The oracle is gone: a member of A only creates the name project B holds and succeeds; the clash answer inside A does not depend on B.</summary>
    [Fact]
    public async Task Create_NameHeldByHiddenProject_Succeeds_AndTheCollisionAnswerInsideAIsTheSameWithOrWithoutB()
    {
        var onlyInA = "Only-A-" + Guid.NewGuid().ToString("N")[..8];
        var inBoth = "Both-" + Guid.NewGuid().ToString("N")[..8];
        var heldByB = "Held-By-B-" + Guid.NewGuid().ToString("N")[..8];
        await NewWorkflowAsync(_projectA, onlyInA);
        await NewWorkflowAsync(_projectA, inBoth);
        await NewWorkflowAsync(_projectB, inBoth);
        await NewWorkflowAsync(_projectB, heldByB);

        var viaHeld = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = heldByB, projectId = _projectA });
        var clashA = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = onlyInA, projectId = _projectA });
        var clashBoth = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = inBoth, projectId = _projectA });

        Assert.Equal(HttpStatusCode.Created, viaHeld.Status);
        AssertGeneric409(clashA, onlyInA);
        AssertGeneric409(clashBoth, inBoth);
        Assert.Equal(clashA.Body, clashBoth.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = "x-" + Guid.NewGuid().ToString("N"), projectId = _projectB })).Status);
    }

    /// <summary>Rename: onto a name the other project holds succeeds (204); onto a name its own project holds is the generic 409; no-project rename follows the same rule.</summary>
    [Fact]
    public async Task Rename_OntoOtherProjectsName_Succeeds_OntoOwnScopesName_Is409()
    {
        var mineA = await NewWorkflowAsync(_projectA, "Mine-" + Guid.NewGuid().ToString("N")[..8]);
        var peerA = "Peer-" + Guid.NewGuid().ToString("N")[..8];
        var inB = "InB-" + Guid.NewGuid().ToString("N")[..8];
        var inNone = "InNone-" + Guid.NewGuid().ToString("N")[..8];
        await NewWorkflowAsync(_projectA, peerA);
        await NewWorkflowAsync(_projectB, inB);
        await NewWorkflowAsync(null, inNone);
        var loose = await NewWorkflowAsync(null, "Loose-" + Guid.NewGuid().ToString("N")[..8]);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mineA}", new { name = inB, description = (string?)null })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mineA}", new { name = inNone, description = (string?)null })).Status);
        AssertGeneric409(await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mineA}", new { name = peerA, description = (string?)null }), peerA);
        AssertGeneric409(await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{loose}", new { name = inNone, description = (string?)null }), inNone);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{loose}", new { name = inB, description = (string?)null })).Status);
    }

    /// <summary>The list, the single read and the release overview carry projectName: an Admin sees both duplicates named; a member sees only A's and never B's name.</summary>
    [Fact]
    public async Task ListGetAndReleaseOverview_NameTheProject_ForReachableProjectsOnly()
    {
        var name = "Dup-" + Guid.NewGuid().ToString("N")[..8];
        var wfA = await NewWorkflowAsync(_projectA, name);
        var wfB = await NewWorkflowAsync(_projectB, name);
        var wfNone = await NewWorkflowAsync(null, name);

        var adminList = Items(await SendAsync("Admin", HttpMethod.Get, "/api/v1/workflows", null)).Where(i => i.GetProperty("name").GetString() == name).ToList();
        var memberReply = await SendAsync("Author", HttpMethod.Get, "/api/v1/workflows", null);
        var memberList = Items(memberReply).Where(i => i.GetProperty("name").GetString() == name).ToList();

        Assert.Equal(3, adminList.Count);
        Assert.Equal(_projectAName, ById(adminList, wfA).GetProperty("projectName").GetString());
        Assert.Equal(_projectBName, ById(adminList, wfB).GetProperty("projectName").GetString());
        Assert.Equal(JsonValueKind.Null, ById(adminList, wfNone).GetProperty("projectName").ValueKind);
        Assert.Equal(2, memberList.Count);
        Assert.DoesNotContain(memberList, i => i.GetProperty("workflowId").GetGuid() == wfB);
        Assert.DoesNotContain(_projectBName, memberReply.Body);

        var single = await SendAsync("Author", HttpMethod.Get, $"/api/v1/workflows/{wfA}", null);
        Assert.Equal(_projectAName, single.Json.GetProperty("projectName").GetString());
        Assert.Equal(_projectB.ToString(), (await SendAsync("Admin", HttpMethod.Get, $"/api/v1/workflows/{wfB}", null)).Json.GetProperty("projectId").GetString());
        Assert.Equal(_projectBName, (await SendAsync("Admin", HttpMethod.Get, $"/api/v1/workflows/{wfB}", null)).Json.GetProperty("projectName").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("Author", HttpMethod.Get, $"/api/v1/workflows/{wfB}", null)).Status);

        var adminOverview = Items(await SendAsync("Admin", HttpMethod.Get, "/api/v1/workflows/release-overview", null)).Where(i => i.GetProperty("name").GetString() == name).ToList();
        var memberOverviewReply = await SendAsync("Author", HttpMethod.Get, "/api/v1/workflows/release-overview", null);
        Assert.Equal(_projectAName, ById(adminOverview, wfA).GetProperty("projectName").GetString());
        Assert.Equal(_projectBName, ById(adminOverview, wfB).GetProperty("projectName").GetString());
        Assert.DoesNotContain(_projectBName, memberOverviewReply.Body);
    }

    /// <summary>
    /// With the duplicate present, promoting each workflow's own version promotes exactly that workflow: its promoted graph is its own
    /// (distinguished by node display name), the other workflow stays unpromoted until promoted, and the release overview attributes each
    /// live version to the right workflow and project.
    /// </summary>
    [Fact]
    public async Task Promotion_OfEachSameNamedWorkflow_PromotesTheRightOne()
    {
        var name = "Promo-" + Guid.NewGuid().ToString("N")[..8];
        var wfA = await NewWorkflowAsync(_projectA, name);
        var wfB = await NewWorkflowAsync(_projectB, name);
        var versionA = await SaveDraftAsync(wfA, "graph-of-A");
        var versionB = await SaveDraftAsync(wfB, "graph-of-B");

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Project Owner", HttpMethod.Post, $"/api/v1/workflows/versions/{versionA}/promote", new { environment = "Dev" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("Project Owner", HttpMethod.Get, $"/api/v1/workflows/{wfB}/promoted?environment=Dev", null)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("Project Owner", HttpMethod.Post, $"/api/v1/workflows/versions/{versionB}/promote", new { environment = "Dev" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Admin", HttpMethod.Post, $"/api/v1/workflows/versions/{versionB}/promote", new { environment = "Dev" })).Status);

        Assert.Equal("graph-of-A", await PromotedDisplayNameAsync("Project Owner", wfA));
        Assert.Equal("graph-of-B", await PromotedDisplayNameAsync("Admin", wfB));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM registry.WorkflowPromotions WHERE WorkflowId = @W AND PromotedVersionId = @V", ("@W", wfA), ("@V", versionA)));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM registry.WorkflowPromotions WHERE WorkflowId = @W AND PromotedVersionId = @V", ("@W", wfB), ("@V", versionB)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM registry.WorkflowPromotions WHERE WorkflowId = @W AND PromotedVersionId = @V", ("@W", wfA), ("@V", versionB)));

        var overview = Items(await SendAsync("Admin", HttpMethod.Get, "/api/v1/workflows/release-overview", null)).Where(i => i.GetProperty("name").GetString() == name).ToList();
        foreach (var (wf, version, project) in new[] { (wfA, versionA, _projectA), (wfB, versionB, _projectB) })
        {
            var row = ById(overview, wf);
            Assert.Equal(project, row.GetProperty("projectId").GetGuid());
            var dev = row.GetProperty("environments").EnumerateArray().Single(e => e.GetProperty("environment").GetString() == "Dev");
            Assert.Equal(version, dev.GetProperty("versionId").GetGuid());
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>One response with its parsed JSON (default when the body is not JSON).</summary>
    private sealed record Reply(HttpStatusCode Status, string Body, JsonElement Json);

    /// <summary>Asserts the generic 409: fixed message and code, with no name, project id, project name or tenant id in the body.</summary>
    private void AssertGeneric409(Reply reply, string name)
    {
        Assert.Equal(HttpStatusCode.Conflict, reply.Status);
        Assert.Equal(GenericMessage, reply.Json.GetProperty("error").GetString());
        Assert.Equal("name_not_available", reply.Json.GetProperty("code").GetString());
        Assert.DoesNotContain(name, reply.Body);
        Assert.DoesNotContain(_projectB.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_projectBName, reply.Body);
        Assert.DoesNotContain(_tenantId.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The item objects of a list or paged reply.</summary>
    private static List<JsonElement> Items(Reply reply)
    {
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var items = reply.Json.ValueKind == JsonValueKind.Array ? reply.Json : reply.Json.GetProperty("items");
        return items.EnumerateArray().ToList();
    }

    /// <summary>The row of a workflow id.</summary>
    private static JsonElement ById(List<JsonElement> rows, Guid workflowId) => rows.Single(r => r.GetProperty("workflowId").GetGuid() == workflowId);

    /// <summary>Sends a request as a persona.</summary>
    private async Task<Reply> SendAsync(string persona, HttpMethod method, string path, object? body)
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MintToken(_user[persona]));
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var trimmed = text.TrimStart();
        var json = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new Reply(response.StatusCode, text, json);
    }

    /// <summary>Saves a one-node draft whose node display name identifies the workflow; returns the version id.</summary>
    private async Task<Guid> SaveDraftAsync(Guid workflowId, string displayName)
    {
        var graph = new
        {
            authorId = Guid.Empty,
            startNodeId = "start",
            nodes = new[] { new { nodeId = "start", nodeType = "terminal", displayName, properties = new Dictionary<string, string>() } },
            edges = Array.Empty<object>(),
        };
        var reply = await SendAsync("Admin", HttpMethod.Post, $"/api/v1/workflows/{workflowId}/versions/draft", graph);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Json.GetProperty("workflowVersionId").GetGuid();
    }

    /// <summary>The display name of the first node of a workflow's Dev-promoted graph.</summary>
    private async Task<string?> PromotedDisplayNameAsync(string persona, Guid workflowId)
    {
        var reply = await SendAsync(persona, HttpMethod.Get, $"/api/v1/workflows/{workflowId}/promoted?environment=Dev", null);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Json.GetProperty("nodes").EnumerateArray().First().GetProperty("displayName").GetString();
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
    private static async Task<int> CountAsync(string sql, params (string Name, object Value)[] parameters)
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
            ("@U", id), ("@E", $"{id:N}@registry.names.tests.local"), ("@S", $"registry-names-{id:N}"), ("@D", $"Names {persona}"), ("@T", _tenantId), ("@P", persona));
        return id;
    }

    /// <summary>Inserts an active project with the given name.</summary>
    private async Task<Guid> NewProjectAsync(string name)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _tenantId), ("@N", name), ("@U", _user["Admin"]));
        return id;
    }

    /// <summary>Inserts a workflow definition with a name (project optional).</summary>
    private async Task<Guid> NewWorkflowAsync(Guid? projectId, string name)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", id), ("@T", _tenantId), ("@N", name), ("@U", _user["Admin"]), ("@P", projectId));
        return id;
    }
}
