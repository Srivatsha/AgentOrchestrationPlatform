// File: AgentHubServerHttpTests.cs
// HTTP-level proof of the build-library-console server half, against the real Gateway host, real JWT validation,
// the real permission handler, the real database personas and real SQL Server (no fake on the path):
//   * POST /api/v1/tools/{id}/archive and /unarchive: Admin only 204 (idempotent), Project Owner, Author, Approver and
//     Viewer 403 for both (and the tool is unchanged), another tenant's tool the same 404 as a missing one;
//   * GET /api/v1/tools?includeArchived=true: a caller holding tools.archive sees archived tools with archivedAt and
//     isArchived, anyone else gets 403 (and the default list never shows archived tools); a read by id shows isArchived;
//   * GET /api/v1/agents/{id}/usage: the workflow versions that pin the agent, workflows in projects the caller is not a
//     member of are OMITTED (no error, no count), a no-project workflow is visible, a Tenant Admin sees everything, a
//     graph that merely mentions the id (not an agent.invoke pin) is not a hit, another tenant's agent is the same 404;
//   * GET /api/v1/tools/{id}/usage: the agent versions that pin the tool, another tenant's tool is the same 404;
//   * the agent version DTO carries the version's caps, and GET /api/v1/agents/settings stays administrator-only.
// Security review additions (2026-11-14): the Project Owner persona is refused archive, unarchive and includeArchived (owner decision 2026-11-14);
// includeArchived malformed = 400 and without tools.archive = 403; where-used omits soft-deleted workflows, finds non-canonical
// pins, applies its cap after project filtering and reports truncation; agent and tool reads withhold unreachable project names.
// The persona matrix for the routes is in AgentCatalogRoutePermissionTests.
// build-destination-simplification (deliverable 4): saving a secure text tool draft (a Credential asset) needs access to the tool's project, else the same 404.
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation as the stranger tenant) through HeldTenants: the archive, usage and project-visibility checks read the
// tenant's whole tool, agent and workflow state. Tool, agent and project names carry the "tst-" prefix (published versions are immutable and stay behind); draft agents and tools are removed
// and the workflows are purged when the hold ends.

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
    private static string UniqueName() => FixedTestData.UniqueName("hub");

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
        var created = await client.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent") });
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

    /// <summary>Only Admin archives and unarchives (idempotent, 204); Project Owner, Author, Approver and Viewer are 403 for both and the tool is unchanged; a foreign or missing tool is 404.</summary>
    [Fact]
    public async Task ArchiveAndUnarchive_AdminOnly_Others403_ForeignIs404()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenant = held.Tenant;
        var stranger = held.Other!;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var toolId = await CreateToolAsync(admin);

        foreach (var persona in new[] { "Project Owner", "Author", "Approver", "Viewer" })
        {
            using var client = await tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        foreach (var persona in new[] { "Project Owner", "Author", "Approver", "Viewer" })
        {
            using var client = await tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));

        Assert.Equal(HttpStatusCode.NotFound, (await strangerAdmin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/tools/{Guid.NewGuid()}/unarchive", null)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
    }

    /// <summary>The archived list is for tools.archive holders only (Admin; Project Owner, Author, Approver and Viewer get 403); the default list hides archived tools; a read by id shows the archived state.</summary>
    [Fact]
    public async Task IncludeArchived_IsForArchivers_AndTheDefaultListHidesArchivedTools()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenant = held.Tenant;
        var stranger = held.Other!;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var activeId = await CreateToolAsync(admin);
        var archivedId = await CreateToolAsync(admin);
        var foreignId = await CreateToolAsync(strangerAdmin);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{archivedId}/archive", null)).StatusCode);

        var all = await HeldTenants.ListAllAsync(admin, "/api/v1/tools?includeArchived=true");
        Assert.True(HasId(all, "toolId", activeId));
        Assert.True(HasId(all, "toolId", archivedId));
        Assert.False(HasId(all, "toolId", foreignId));
        var archivedRow = all.EnumerateArray().Single(t => t.GetProperty("toolId").GetGuid() == archivedId);
        Assert.True(archivedRow.GetProperty("isArchived").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, archivedRow.GetProperty("archivedAt").ValueKind);
        Assert.False(all.EnumerateArray().Single(t => t.GetProperty("toolId").GetGuid() == activeId).GetProperty("isArchived").GetBoolean());

        foreach (var persona in new[] { "Project Owner", "Author", "Approver", "Viewer" })
        {
            using var client = await tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tools?includeArchived=true")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/tools")).StatusCode);
            Assert.False(HasId(await HeldTenants.ListAllAsync(client, "/api/v1/tools"), "toolId", archivedId));
            var detail = await JsonAsync(await client.GetAsync($"/api/v1/tools/{archivedId}"));
            Assert.True(detail.GetProperty("tool").GetProperty("isArchived").GetBoolean());
        }

        var defaultList = await HeldTenants.ListAllAsync(admin, "/api/v1/tools");
        Assert.True(HasId(defaultList, "toolId", activeId));
        Assert.False(HasId(defaultList, "toolId", archivedId));
        Assert.False((await HeldTenants.ListAllAsync(admin, "/api/v1/tools?includeArchived=false")).EnumerateArray().Any(t => t.GetProperty("toolId").GetGuid() == archivedId));
    }

    /// <summary>An unarchived tool is usable again over HTTP: an agent can pin it, and it is back in the default list.</summary>
    [Fact]
    public async Task Unarchive_RestoresTheTool_ForAgentsAndLists()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var (toolId, versionId) = await PublishedToolAsync(admin);
        var agent = await admin.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent") });
        var agentId = (await JsonAsync(agent)).GetProperty("agentId").GetGuid();
        object Body() => new { systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = new[] { versionId } };

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", Body())).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", Body())).StatusCode);
        Assert.True(HasId(await HeldTenants.ListAllAsync(admin, "/api/v1/tools"), "toolId", toolId));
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
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenant = held.Tenant;
        var stranger = held.Other!;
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
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenant = held.Tenant;
        var stranger = held.Other!;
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
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var projectId = await NewProjectAsync(tenant);
        var created = await admin.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent"), projectId });
        var agentId = (await JsonAsync(created)).GetProperty("agentId").GetGuid();
        var draft = await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(),
            maxToolCallsPerResponse = 3, maxToolCallsPerNode = 9
        });
        var versionId = (await JsonAsync(draft)).GetProperty("agentVersionId").GetGuid();

        var list = await HeldTenants.ListAllAsync(admin, "/api/v1/agents");
        var row = list.EnumerateArray().Single(a => a.GetProperty("agentId").GetGuid() == agentId);
        Assert.Equal(projectId, row.GetProperty("projectId").GetGuid());
        Assert.StartsWith("tst-hubproj-", row.GetProperty("projectName").GetString());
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

    /// <summary>Reads a project's stored name (the names are unique "tst-" names, so the test reads them back instead of rebuilding them).</summary>
    /// <param name="projectId">The project id.</param>
    /// <returns>The project name.</returns>
    private static async Task<string> ProjectNameAsync(Guid projectId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM projects.Projects WHERE ProjectId = @P;";
        command.Parameters.AddWithValue("@P", projectId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Inserts a project in the tenant named so the test can recognize it.</summary>
    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", FixedTestData.UniqueName("hubproj")), ("@U", tenant.Users["Admin"]));
        return id;
    }

    /// <summary>Inserts a workflow with one Draft version whose graph pins the agent version in an agent.invoke node (or, for a decoy, only names it in a description).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="projectId">The workflow's project, or null.</param>
    /// <param name="agentId">The agent id written into the node.</param>
    /// <param name="agentVersionId">The pinned agent version.</param>
    /// <param name="decoy">True to only mention the id outside an agent.invoke pin.</param>
    /// <param name="pinText">The exact AgentVersionId text to store (default the lowercase hyphenated form); the registry stores what the client sent.</param>
    /// <param name="deleted">True to insert the workflow already soft-deleted (DeletedAt set).</param>
    private static async Task<Guid> NewPinningWorkflowAsync(
        PersonaTenant tenant, Guid? projectId, Guid agentId, Guid agentVersionId, bool decoy = false, string? pinText = null, bool deleted = false)
    {
        var workflowId = Guid.NewGuid();
        var pin = pinText ?? agentVersionId.ToString();
        var graph = decoy
            ? $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"notification.webhook\",\"DisplayName\":\"{agentVersionId}\",\"Properties\":{{\"Note\":\"{agentVersionId}\"}}}}],\"Edges\":[]}}"
            : $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"agent.invoke\",\"DisplayName\":\"Ask\",\"Properties\":{{\"AgentId\":\"{agentId}\",\"AgentVersionId\":\"{pin}\"}}}}],\"Edges\":[]}}";
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId, DeletedAt)
              VALUES (@W, @T, @N, 'hub usage test', @U, SYSUTCDATETIME(), @P, CASE WHEN @D = 1 THEN SYSUTCDATETIME() ELSE NULL END);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (NEWID(), @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", tenant.TenantId), ("@N", $"hub-{workflowId:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId), ("@G", graph), ("@D", deleted ? 1 : 0));
        return workflowId;
    }

    // ------------------------------------------------------------------ security review additions (2026-11-14)

    /// <summary>
    /// Owner decision 2026-11-14: tools.archive is held by the Admin persona only. A Project Owner gets 403 on archive, unarchive and
    /// GET ?includeArchived=true (for a tenant-wide tool and another project's tool alike, and the tool's state is unchanged), while a
    /// tenant Admin succeeds on all three.
    /// </summary>
    [Fact]
    public async Task ProjectOwnerPersona_IsRefusedArchiveUnarchiveAndIncludeArchived_AdminSucceeds()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var owner = await tenant.ClientAsync(_factory, "Project Owner");
        var otherProject = await NewProjectAsync(tenant);
        var tenantWideTool = await CreateToolAsync(admin);
        var created = await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d", projectId = otherProject });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var otherProjectTool = (await JsonAsync(created)).GetProperty("toolId").GetGuid();
        Assert.Equal(0, await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P AND UserId = @U", ("@P", otherProject), ("@U", tenant.Users["Project Owner"])));

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/tools?includeArchived=true")).StatusCode);
        foreach (var toolId in new[] { tenantWideTool, otherProjectTool })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
            Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
            Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/unarchive", null)).StatusCode);
            Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));
        }
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/tools?includeArchived=true")).StatusCode);
    }

    /// <summary>includeArchived: a malformed boolean is 400 for everyone (model binding), and a caller without tools.archive asking for true is 403, never 404 or 500.</summary>
    [Fact]
    public async Task IncludeArchived_MalformedBooleanIs400_AndWithoutToolsArchiveIs403()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        using var author = await tenant.ClientAsync(_factory, "Author");

        foreach (var client in new[] { admin, viewer })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/tools?includeArchived=maybe")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/tools?includeArchived=2")).StatusCode);
        }

        foreach (var client in new[] { viewer, author })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tools?includeArchived=true")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tools?includeArchived=TRUE")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/tools?includeArchived=false")).StatusCode);
        }
    }

    /// <summary>
    /// Agent where-used: a soft-deleted workflow pinning the agent is omitted; a pin stored in a non-canonical GUID form (upper case,
    /// braces, the 32-digit N form), which promotion and the Runner both accept, is still found; truncated is false for a small result.
    /// </summary>
    [Fact]
    public async Task AgentUsage_OmitsSoftDeletedWorkflows_AndFindsNonCanonicalPins()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var (agentId, agentVersionId) = await AgentWithDraftAsync(admin);
        var live = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId);
        var deleted = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId, deleted: true);
        var upper = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId, pinText: agentVersionId.ToString("D").ToUpperInvariant());
        var braces = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId, pinText: agentVersionId.ToString("B"));
        var nForm = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId, pinText: agentVersionId.ToString("N"));

        var usage = await JsonAsync(await admin.GetAsync($"/api/v1/agents/{agentId}/usage"));
        var workflows = usage.GetProperty("workflows");

        Assert.DoesNotContain(workflows.EnumerateArray(), w => w.GetProperty("workflowId").GetGuid() == deleted);
        Assert.True(new[] { live, upper, braces, nForm }.All(w => HasId(workflows, "workflowId", w)));
        Assert.Equal(4, workflows.GetArrayLength());
        Assert.False(usage.GetProperty("truncated").GetBoolean());
    }

    /// <summary>
    /// The usage cap counts only rows the caller may see: 600 pinning workflows in a project the Author is not in (named to sort FIRST)
    /// cannot crowd out the one visible no-project workflow, so the Author sees it and truncated is false; the Admin, who sees all 601,
    /// gets the 500-row cap and truncated true, so a capped list is never presented as complete.
    /// </summary>
    [Fact]
    public async Task AgentUsage_CapAppliesAfterProjectFiltering_AndTruncationIsVisible()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var author = await tenant.ClientAsync(_factory, "Author");
        var (agentId, agentVersionId) = await AgentWithDraftAsync(admin);
        var hiddenProject = await NewProjectAsync(tenant);
        var graph = $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"agent.invoke\",\"DisplayName\":\"Ask\",\"Properties\":{{\"AgentId\":\"{agentId}\",\"AgentVersionId\":\"{agentVersionId}\"}}}}],\"Edges\":[]}}";
        await ExecAsync(
            @"DECLARE @Ids TABLE (WorkflowId UNIQUEIDENTIFIER, N INT);
              INSERT INTO @Ids (WorkflowId, N)
              SELECT TOP (600) NEWID(), ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) FROM sys.all_objects a CROSS JOIN sys.all_objects b;
              INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              SELECT WorkflowId, @T, CONCAT('a-hidden-', FORMAT(N, '0000'), '-', CONVERT(NVARCHAR(36), WorkflowId)), 'hub cap test', @U, SYSUTCDATETIME(), @P FROM @Ids;
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              SELECT NEWID(), WorkflowId, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME() FROM @Ids;",
            ("@T", tenant.TenantId), ("@U", tenant.Users["Admin"]), ("@P", hiddenProject), ("@G", graph));
        var visible = await NewPinningWorkflowAsync(tenant, null, agentId, agentVersionId);

        var forAuthor = await JsonAsync(await author.GetAsync($"/api/v1/agents/{agentId}/usage"));
        var forAdmin = await JsonAsync(await admin.GetAsync($"/api/v1/agents/{agentId}/usage"));

        Assert.Equal(new[] { visible }, forAuthor.GetProperty("workflows").EnumerateArray().Select(w => w.GetProperty("workflowId").GetGuid()));
        Assert.False(forAuthor.GetProperty("truncated").GetBoolean());
        Assert.Equal(500, forAdmin.GetProperty("workflows").GetArrayLength());
        Assert.True(forAdmin.GetProperty("truncated").GetBoolean());
    }

    /// <summary>
    /// Agent and tool reads withhold the NAME of a project the caller cannot reach (the projects list never shows it to a non-member):
    /// an Author who is not a member sees the project id but a null project name; a member and the Admin see the name.
    /// </summary>
    [Fact]
    public async Task AgentAndToolReads_WithholdTheProjectName_FromNonMembers()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var author = await tenant.ClientAsync(_factory, "Author");
        using var approver = await tenant.ClientAsync(_factory, "Approver");
        var projectId = await NewProjectAsync(tenant);
        await ExecAsync(
            "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Approver';",
            ("@P", projectId), ("@U", tenant.Users["Approver"]), ("@T", tenant.TenantId));
        var agent = await admin.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent"), projectId });
        var agentId = (await JsonAsync(agent)).GetProperty("agentId").GetGuid();
        var tool = await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d", projectId });
        var toolId = (await JsonAsync(tool)).GetProperty("toolId").GetGuid();

        async Task<(JsonElement AgentRow, JsonElement AgentRead, JsonElement ToolRow, JsonElement ToolRead)> ReadAllAsync(HttpClient client) => (
            (await HeldTenants.ListAllAsync(client, "/api/v1/agents")).EnumerateArray().Single(a => a.GetProperty("agentId").GetGuid() == agentId),
            (await JsonAsync(await client.GetAsync($"/api/v1/agents/{agentId}"))).GetProperty("agent"),
            (await HeldTenants.ListAllAsync(client, "/api/v1/tools")).EnumerateArray().Single(t => t.GetProperty("toolId").GetGuid() == toolId),
            (await JsonAsync(await client.GetAsync($"/api/v1/tools/{toolId}"))).GetProperty("tool"));

        var hidden = await ReadAllAsync(author);
        foreach (var row in new[] { hidden.AgentRow, hidden.AgentRead, hidden.ToolRow, hidden.ToolRead })
        {
            Assert.Equal(projectId, row.GetProperty("projectId").GetGuid());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("projectName").ValueKind);
        }

        foreach (var client in new[] { approver, admin })
        {
            var seen = await ReadAllAsync(client);
            foreach (var row in new[] { seen.AgentRow, seen.AgentRead, seen.ToolRow, seen.ToolRead })
            {
                Assert.Equal(await ProjectNameAsync(projectId), row.GetProperty("projectName").GetString());
            }
        }
    }

    /// <summary>
    /// Browser secure text (build-destination-simplification deliverable 4): saving a tool draft whose fixed parameters name a Credential asset needs access to the tool's project
    /// (the asset is looked up there): a non-member Author gets the same 404 as a missing tool; once a member, the request reaches the catalog's own validation (here the pin is
    /// unknown, 400). A draft without a secure reference is not gated.
    /// </summary>
    [Fact]
    public async Task SecureTextToolDraft_NeedsAccessToTheToolsProject()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var author = await tenant.ClientAsync(_factory, "Author");
        var projectId = await NewProjectAsync(tenant);
        var tool = await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d", projectId });
        var toolId = (await JsonAsync(tool)).GetProperty("toolId").GetGuid();
        object Draft(bool secure) => new
        {
            connectorType = "BrowserAutomation", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "Write",
            connectorDefinitionVersionId = Guid.NewGuid(), connectionId = Guid.NewGuid(), definitionOperationKey = "type_into",
            fixedParameters = secure
                ? (object)new { secureTextRef = new { credentialAsset = "Portal login", field = "password" } }
                : new { target = new { strictSelector = "#pw" } },
        };

        var hidden = await author.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", Draft(secure: true));
        var missing = await author.PutAsJsonAsync($"/api/v1/tools/{Guid.NewGuid()}/draft", Draft(secure: true));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(missing.StatusCode, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", Draft(secure: false))).StatusCode); // not gated: the unknown pin is refused

        await ExecAsync(
            "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectId), ("@U", tenant.Users["Author"]), ("@T", tenant.TenantId));
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", Draft(secure: true))).StatusCode); // a member reaches the catalog's validation
    }
}
