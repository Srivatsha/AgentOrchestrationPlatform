// File: AgentUsageProjectNameTests.cs
// build-workflow-names-per-project: workflow names repeat across projects, so each row of GET /api/v1/agents/{id}/usage carries its
// project's name. Through the real host and database this proves that two same-named workflows in projects A and B, both pinning one
// agent version, are reported to a member of A as A's row only (with A's project name, and B's name nowhere in the raw body), and to a
// tenant Admin as both rows, each with its own project name.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Project names on the agent where-used list; see this file's header.</summary>
public sealed class AgentUsageProjectNameTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public AgentUsageProjectNameTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>A member of A sees only A's row and name; an Admin sees both rows with their own names.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Create an agent version and two projects with distinct names; make the Author a member of A only.
    /// 2. Seed a workflow named identically in A and B, each pinning the agent version.
    /// 3. The Author's raw response holds A's row and A's name, and B's project name and project id appear nowhere.
    /// 4. The Admin's response holds both rows, each paired with its own project name.
    /// </remarks>
    [Fact]
    public async Task Usage_SameNamedWorkflowsInTwoProjects_MemberSeesOnlyOwnProjectName_AdminSeesBoth()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var created = await admin.PostAsJsonAsync("/api/v1/agents", new { name = "agent hub_" + Guid.NewGuid().ToString("N")[..12] });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agentId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agentId").GetGuid();
        var draft = await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(),
            maxToolCallsPerResponse = 3, maxToolCallsPerNode = 9
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var agentVersionId = (await draft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agentVersionId").GetGuid();

        var tag = Guid.NewGuid().ToString("N")[..10];
        var nameA = "Alpha-Unit-" + tag;
        var nameB = "Bravo-Hidden-" + tag;
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", projectA), ("@T", tenant.TenantId), ("@N", nameA), ("@U", tenant.Users["Admin"]));
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", projectB), ("@T", tenant.TenantId), ("@N", nameB), ("@U", tenant.Users["Admin"]));
        await ExecAsync(
            "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectA), ("@U", tenant.Users["Author"]), ("@T", tenant.TenantId));
        var sharedName = "Shared-Flow-" + tag;
        var wfA = await NewPinningWorkflowAsync(tenant, projectA, sharedName, agentId, agentVersionId);
        var wfB = await NewPinningWorkflowAsync(tenant, projectB, sharedName, agentId, agentVersionId);

        using var author = await tenant.ClientAsync(_factory, "Author");
        var authorResponse = await author.GetAsync($"/api/v1/agents/{agentId}/usage");
        Assert.Equal(HttpStatusCode.OK, authorResponse.StatusCode);
        var authorRaw = await authorResponse.Content.ReadAsStringAsync();
        var authorRows = JsonDocument.Parse(authorRaw).RootElement.GetProperty("workflows").EnumerateArray().ToList();
        var onlyA = Assert.Single(authorRows);
        Assert.Equal(wfA, onlyA.GetProperty("workflowId").GetGuid());
        Assert.Equal(nameA, onlyA.GetProperty("projectName").GetString());
        Assert.DoesNotContain(nameB, authorRaw);
        Assert.DoesNotContain(projectB.ToString(), authorRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(wfB.ToString(), authorRaw, StringComparison.OrdinalIgnoreCase);

        var adminRows = JsonDocument.Parse(await (await admin.GetAsync($"/api/v1/agents/{agentId}/usage")).Content.ReadAsStringAsync())
            .RootElement.GetProperty("workflows").EnumerateArray().ToList();
        Assert.Equal(2, adminRows.Count);
        Assert.Equal(nameA, adminRows.Single(r => r.GetProperty("workflowId").GetGuid() == wfA).GetProperty("projectName").GetString());
        Assert.Equal(nameB, adminRows.Single(r => r.GetProperty("workflowId").GetGuid() == wfB).GetProperty("projectName").GetString());
    }

    /// <summary>Inserts a workflow with one Draft version whose graph pins the agent version in an agent.invoke node.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="projectId">The workflow's project.</param>
    /// <param name="name">The workflow name.</param>
    /// <param name="agentId">The agent id written into the node.</param>
    /// <param name="agentVersionId">The pinned agent version.</param>
    private static async Task<Guid> NewPinningWorkflowAsync(PersonaTenant tenant, Guid projectId, string name, Guid agentId, Guid agentVersionId)
    {
        var workflowId = Guid.NewGuid();
        var graph = $"{{\"StartNodeId\":\"n1\",\"Nodes\":[{{\"NodeId\":\"n1\",\"NodeType\":\"agent.invoke\",\"DisplayName\":\"Ask\",\"Properties\":{{\"AgentId\":\"{agentId}\",\"AgentVersionId\":\"{agentVersionId}\"}}}}],\"Edges\":[]}}";
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'usage project name test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (NEWID(), @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", tenant.TenantId), ("@N", name), ("@U", tenant.Users["Admin"]), ("@P", projectId), ("@G", graph));
        return workflowId;
    }

    /// <summary>Executes one parameterized statement.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
