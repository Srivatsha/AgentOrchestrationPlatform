// File: AgentHubServerHttpTests.cs
// HTTP-level proof of the build-library-console server half, against the real Gateway host, real JWT validation,
// the real permission handler, the real database personas and real SQL Server (no fake on the path):
//   * POST /api/v1/tools/{id}/archive and /unarchive: Admin and Project Owner 204 (idempotent), Author, Approver and
//     Viewer 403 for both (and the tool is unchanged), another tenant's tool the same 404 as a missing one;
//   * GET /api/v1/tools?includeArchived=true: a caller holding tools.archive sees archived tools with archivedAt and
//     isArchived, anyone else gets 403 (and the default list never shows archived tools); a read by id shows isArchived;
//   * GET /api/v1/agents/{id}/usage: the workflow versions that pin the agent, workflows in projects the caller is not a
//     member of are OMITTED (no error, no count), a no-project workflow is visible, a Tenant Admin sees everything, a
//     graph that merely mentions the id (not an agent.invoke pin) is not a hit, another tenant's agent is the same 404;
//   * GET /api/v1/tools/{id}/usage: the agent versions that pin the tool, another tenant's tool is the same 404;
//   * the agent version DTO carries the version's caps, and GET /api/v1/agents/settings stays administrator-only.
// The persona matrix for the routes is in AgentCatalogRoutePermissionTests.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>HTTP behaviour of the Agent Hub server routes; see the file header.</summary>
public sealed class AgentHubServerHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public AgentHubServerHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Reads a response body as JSON.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>A unique name valid for every provider.</summary>
    private static string UniqueName() => "hub_" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>Runs a parameterized non-query statement on the test database.</summary>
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

    /// <summary>Creates a tool (no versions) as the client and returns its id.</summary>
    private static async Task<Guid> CreateToolAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("toolId").GetGuid();
    }

    /// <summary>Creates and publishes a read-only tool as the client (an Admin may publish a read-only tool without a credential), returning tool and version ids.</summary>
    private static async Task<(Guid ToolId, Guid VersionId)> PublishedToolAsync(HttpClient admin)
    {
        var toolId = await CreateToolAsync(admin);
        var draft = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{\"url\":\"https://example.test\"}", inputSchemaJson = "{\"type\":\"object\"}", sideEffect = "ReadOnly"
        });
        var versionId = (await JsonAsync(draft)).GetProperty("toolVersionId").GetGuid();
        var read = await admin.GetAsync($"/api/v1/tools/versions/{versionId}");
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tools/versions/{versionId}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(publish)).StatusCode);
        return (toolId, versionId);
    }

    /// <summary>Creates an agent and a draft version (optionally pinning tool versions), returning agent and version ids.</summary>
    private static async Task<(Guid AgentId, Guid VersionId)> AgentWithDraftAsync(HttpClient client, params Guid[] toolVersions)
    {
        var created = await client.PostAsJsonAsync("/api/v1/agents", new { name = "agent " + UniqueName() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agentId = (await JsonAsync(created)).GetProperty("agentId").GetGuid();
        var draft = await client.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = toolVersions,
            maxToolCallsPerResponse = 3, maxToolCallsPerNode = 9
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        return (agentId, (await JsonAsync(draft)).GetProperty("agentVersionId").GetGuid());
    }

    /// <summary>Whether an array of objects contains one whose property equals the id.</summary>
    private static bool HasId(JsonElement array, string property, Guid id) => array.EnumerateArray().Any(e => e.GetProperty(property).GetGuid() == id);

    /// <summary>Admin and Project Owner archive and unarchive (idempotent, 204); Author, Approver and Viewer are 403 for both and the tool is unchanged; a foreign or missing tool is 404.</summary>
    [Fact]
    public async Task ArchiveAndUnarchive_Admin_And_Owner_Allowed_Others403_ForeignIs404()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var stranger = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var toolId = await CreateToolAsync(admin);

        foreach (var persona in new[] { "Author", "Approver", "Viewer" })
        {
            using var client = await tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        foreach (var persona in new[] { "Author", "Approver", "Viewer" })
        {
            using var client = await tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));

        Assert.Equal(HttpStatusCode.NotFound, (await strangerAdmin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/tools/{Guid.NewGuid()}/unarchive", null)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));

        using var owner = await tenant.ClientAsync(_factory, "Project Owner");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
    }

    /// <summary>The archived list is for tools.archive holders only; the default list hides archived tools; a read by id shows the archived state.</summary>
    [Fact]
    public async Task IncludeArchived_IsForArchivers_AndTheDefaultListHidesArchivedTools()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var stranger = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var activeId = await CreateToolAsync(admin);
        var archivedId = await CreateToolAsync(admin);
        var foreignId = await CreateToolAsync(strangerAdmin);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{archivedId}/archive", null)).StatusCode);

        var all = await JsonAsync(await admin.GetAsync("/api/v1/tools?includeArchived=true"));
        Assert.True(HasId(all, "toolId", activeId));
        Assert.True(HasId(all, "toolId", archivedId));
        Assert.False(HasId(all, "toolId", foreignId));
        var archivedRow = all.EnumerateArray().Single(t => t.GetProperty("toolId").GetGuid() == archivedId);
        Assert.True(archivedRow.GetProperty("isArchived").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, archivedRow.GetProperty("archivedAt").ValueKind);
        Assert.False(all.EnumerateArray().Single(t => t.GetProperty("toolId").GetGuid() == activeId).GetProperty("isArchived").GetBoolean());

        using var owner = await tenant.ClientAsync(_factory, "Project Owner");
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/tools?includeArchived=true")).StatusCode);
        foreach (var persona in new[] { "Author", "Approver", "Viewer" })
        {
            using var client = await tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tools?includeArchived=true")).StatusCode);
            var normal = await client.GetAsync("/api/v1/tools");
            Assert.Equal(HttpStatusCode.OK, normal.StatusCode);
            Assert.False(HasId(await JsonAsync(normal), "toolId", archivedId));
            var detail = await JsonAsync(await client.GetAsync($"/api/v1/tools/{archivedId}"));
            Assert.True(detail.GetProperty("tool").GetProperty("isArchived").GetBoolean());
        }

        var defaultList = await JsonAsync(await admin.GetAsync("/api/v1/tools"));
        Assert.True(HasId(defaultList, "toolId", activeId));
        Assert.False(HasId(defaultList, "toolId", archivedId));
        Assert.False((await JsonAsync(await admin.GetAsync("/api/v1/tools?includeArchived=false"))).EnumerateArray().Any(t => t.GetProperty("toolId").GetGuid() == archivedId));
    }

    /// <summary>An unarchived tool is usable again over HTTP: an agent can pin it, and it is back in the default list.</summary>
    [Fact]
    public async Task Unarchive_RestoresTheTool_ForAgentsAndLists()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var (toolId, versionId) = await PublishedToolAsync(admin);
        var agent = await admin.PostAsJsonAsync("/api/v1/agents", new { name = "agent " + UniqueName() });
        var agentId = (await JsonAsync(agent)).GetProperty("agentId").GetGuid();
        object Body() => new { systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = new[] { versionId } };

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", Body())).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", Body())).StatusCode);
        Assert.True(HasId(await JsonAsync(await admin.GetAsync("/api/v1/tools")), "toolId", toolId));
    }

    /// <summary>Where used for an agent honors project membership: hidden projects are omitted, no-project is visible, an Admin sees all, a decoy mention is not a hit.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Create an agent version; seed workflows in project A, project B and no project that pin it in an agent.invoke node, plus a workflow whose description (not a node) names it.
    /// 2. An Author who is a member of A sees A and the no-project workflow only; an Approver who is a member of nothing sees only the no-project one.
    /// 3. The Admin (not a member of anything) sees A, B and none, and the decoy never appears for anyone.
    /// 4. Another tenant's admin gets the same 404 for this agent as for a missing one.
    /// </remarks>
    [Fact]
    public async Task AgentUsage_OmitsWorkflowsInProjectsTheCallerCannotReach_AndIsTenantScoped()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var stranger = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var (agentId, agentVersionId) = await AgentWithDraftAsync(admin);
        var projectA = await NewProjectAsync(tenant);
        var projectB = await NewProjectAsync(tenant);
        await ExecAsync(
            "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectA), ("@U", tenant.Users["Author"]), ("@T", tenant.TenantId));
        var wfA = await NewPinningWorkflowAsync(tenant, projectA, agentId, agentVersionId);
        var wfB = await NewPinningWorkflowAsync(tenant, projectB, agentId, agentVersionId);
        var wfNone = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId);
        var decoy = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId, decoy: true);

        using var author = await tenant.ClientAsync(_factory, "Author");
        using var approver = await tenant.ClientAsync(_factory, "Approver");
        var authorView = await JsonAsync(await author.GetAsync($"/api/v1/agents/{agentId}/usage"));
        var approverView = await JsonAsync(await approver.GetAsync($"/api/v1/agents/{agentId}/usage"));
        var adminView = await JsonAsync(await admin.GetAsync($"/api/v1/agents/{agentId}/usage"));

        Assert.Equal(agentId, adminView.GetProperty("agentId").GetGuid());
        var forAuthor = authorView.GetProperty("workflows");
        Assert.True(HasId(forAuthor, "workflowId", wfA));
        Assert.True(HasId(forAuthor, "workflowId", wfNone));
        Assert.DoesNotContain(forAuthor.EnumerateArray(), w => w.GetProperty("workflowId").GetGuid() == wfB);
        Assert.DoesNotContain(forAuthor.EnumerateArray(), w => w.GetProperty("workflowId").GetGuid() == decoy);
        Assert.Equal(new[] { wfNone }, approverView.GetProperty("workflows").EnumerateArray().Select(w => w.GetProperty("workflowId").GetGuid()));
        var forAdmin = adminView.GetProperty("workflows");
        Assert.True(new[] { wfA, wfB, wfNone }.All(w => HasId(forAdmin, "workflowId", w)));
        Assert.DoesNotContain(forAdmin.EnumerateArray(), w => w.GetProperty("workflowId").GetGuid() == decoy);
        var row = forAdmin.EnumerateArray().Single(w => w.GetProperty("workflowId").GetGuid() == wfA);
        Assert.Equal(agentVersionId, row.GetProperty("agentVersionId").GetGuid());
        Assert.Equal(1, row.GetProperty("agentVersionNumber").GetInt32());
        Assert.Equal(1, row.GetProperty("workflowVersionNumber").GetInt32());
        Assert.Equal(projectA, row.GetProperty("projectId").GetGuid());
        Assert.Equal("Draft", row.GetProperty("workflowVersionStatus").GetString());

        var foreign = await strangerAdmin.GetAsync($"/api/v1/agents/{agentId}/usage");
        var missing = await strangerAdmin.GetAsync($"/api/v1/agents/{Guid.NewGuid()}/usage");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal((await JsonAsync(missing)).GetProperty("title").GetString(), (await JsonAsync(foreign)).GetProperty("title").GetString());

        // The same agent id never shows another tenant's workflows: the stranger's own workflow pinning a foreign id is not listed for this tenant.
        var strangerAgent = await AgentWithDraftAsync(strangerAdmin);
        await NewPinningWorkflowAsync(stranger, null, strangerAgent.AgentId, agentVersionId);
        Assert.Equal(3, (await JsonAsync(await admin.GetAsync($"/api/v1/agents/{agentId}/usage"))).GetProperty("workflows").GetArrayLength());
    }

    /// <summary>Where used for a tool lists the agent versions that pin its versions and is the same 404 for another tenant.</summary>
    [Fact]
    public async Task ToolUsage_ListsPinningAgentVersions_ForeignIs404()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var stranger = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var (toolId, toolVersionId) = await PublishedToolAsync(admin);
        var (agentId, agentVersionId) = await AgentWithDraftAsync(admin, toolVersionId);
        var (unusedToolId, _) = await PublishedToolAsync(admin);

        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        var usage = await JsonAsync(await viewer.GetAsync($"/api/v1/tools/{toolId}/usage"));
        var row = Assert.Single(usage.GetProperty("agents").EnumerateArray());
        Assert.Equal(agentId, row.GetProperty("agentId").GetGuid());
        Assert.Equal(agentVersionId, row.GetProperty("agentVersionId").GetGuid());
        Assert.Equal(toolVersionId, row.GetProperty("toolVersionId").GetGuid());
        Assert.Empty((await JsonAsync(await admin.GetAsync($"/api/v1/tools/{unusedToolId}/usage"))).GetProperty("agents").EnumerateArray());

        var foreign = await strangerAdmin.GetAsync($"/api/v1/tools/{toolId}/usage");
        var missing = await strangerAdmin.GetAsync($"/api/v1/tools/{Guid.NewGuid()}/usage");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal((await JsonAsync(missing)).GetProperty("title").GetString(), (await JsonAsync(foreign)).GetProperty("title").GetString());
    }

    /// <summary>Agent list and read carry project name, owner display name and archived state; the version DTO carries the caps; settings stay administrator-only.</summary>
    [Fact]
    public async Task AgentReads_CarryHubFields_AndTheVersionDtoCarriesTheCaps_AndSettingsStayAdminOnly()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var projectId = await NewProjectAsync(tenant);
        var created = await admin.PostAsJsonAsync("/api/v1/agents", new { name = "agent " + UniqueName(), projectId });
        var agentId = (await JsonAsync(created)).GetProperty("agentId").GetGuid();
        var draft = await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(),
            maxToolCallsPerResponse = 3, maxToolCallsPerNode = 9
        });
        var versionId = (await JsonAsync(draft)).GetProperty("agentVersionId").GetGuid();

        var list = await JsonAsync(await admin.GetAsync("/api/v1/agents"));
        var row = list.EnumerateArray().Single(a => a.GetProperty("agentId").GetGuid() == agentId);
        Assert.Equal(projectId, row.GetProperty("projectId").GetGuid());
        Assert.StartsWith("hubproj-", row.GetProperty("projectName").GetString());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("ownerDisplayName").GetString()));
        Assert.Equal(tenant.Users["Admin"], row.GetProperty("ownerUserId").GetGuid());
        Assert.False(row.GetProperty("isArchived").GetBoolean());

        var version = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{versionId}"));
        Assert.Equal(3, version.GetProperty("maxToolCallsPerResponse").GetInt32());
        Assert.Equal(9, version.GetProperty("maxToolCallsPerNode").GetInt32());

        using var author = await tenant.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync("/api/v1/agents/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/agents/settings")).StatusCode);
    }

    /// <summary>Inserts a project in the tenant named so the test can recognize it.</summary>
    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", $"hubproj-{id:N}"), ("@U", tenant.Users["Admin"]));
        return id;
    }

    /// <summary>Inserts a workflow with one Draft version whose graph pins the agent version in an agent.invoke node (or, for a decoy, only names it in a description).</summary>
    private static async Task<Guid> NewPinningWorkflowAsync(PersonaTenant tenant, Guid? projectId, Guid agentId, Guid agentVersionId, bool decoy = false)
    {
        var workflowId = Guid.NewGuid();
        var graph = decoy
            ? $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"notification.webhook\",\"DisplayName\":\"{agentVersionId}\",\"Properties\":{{\"Note\":\"{agentVersionId}\"}}}}],\"Edges\":[]}}"
            : $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"agent.invoke\",\"DisplayName\":\"Ask\",\"Properties\":{{\"AgentId\":\"{agentId}\",\"AgentVersionId\":\"{agentVersionId}\"}}}}],\"Edges\":[]}}";
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'hub usage test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (NEWID(), @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", tenant.TenantId), ("@N", $"hub-{workflowId:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId), ("@G", graph));
        return workflowId;
    }
}
