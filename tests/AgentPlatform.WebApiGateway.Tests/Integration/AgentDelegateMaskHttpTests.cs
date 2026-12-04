// File: AgentDelegateMaskHttpTests.cs
// build-agents-as-tools 17.1b-2 (revision 1): through the real host and database, an agent that lives in a project the caller cannot reach is shown to that caller with
// delegateCount 0 and projectName null (pins are project data, the same rule as the version's delegateVersionIds), while a tenant Admin sees the real count and the name.
// This is the controller's MaskProjectNameAsync, reached through GET /api/v1/agents/{id} (the smallest seam: the method is private and no controller-level host exists).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The delegate count mask on the agent detail; see this file's header.</summary>
public sealed class AgentDelegateMaskHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private const string InputSchema = "{\"type\":\"object\",\"properties\":{\"question\":{\"type\":\"string\"}}}";
    private const string OutputSchema = "{\"type\":\"object\",\"properties\":{\"answer\":{\"type\":\"string\"}}}";

    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public AgentDelegateMaskHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>A caller outside the agent's project sees delegateCount 0 and no project name; the Admin sees the real count and the name.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The Admin publishes a tenant-wide callee (schemas; a different person, the Approver, publishes it).
    /// 2. The Admin creates a lead agent in project B, drafts it with schemas and pins the callee.
    /// 3. The Author (a member of project A only) reads the lead: delegateCount 0, projectName null.
    /// 4. The Admin reads the lead: delegateCount 1 and project B's name.
    /// </remarks>
    [Fact]
    public async Task AgentDetail_InAProjectTheCallerCannotReach_MasksDelegateCountAndProjectName()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var approver = await tenant.ClientAsync(_factory, "Approver");
        using var author = await tenant.ClientAsync(_factory, "Author");

        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        var nameB = "tst-Bravo-" + Guid.NewGuid().ToString("N")[..10];
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", projectA), ("@T", tenant.TenantId), ("@N", "tst-Alpha-" + Guid.NewGuid().ToString("N")[..10]), ("@U", tenant.Users["Admin"]));
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", projectB), ("@T", tenant.TenantId), ("@N", nameB), ("@U", tenant.Users["Admin"]));
        await ExecAsync(
            "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectA), ("@U", tenant.Users["Author"]), ("@T", tenant.TenantId));

        var (_, calleeVersion) = await NewAgentAsync(admin, null);
        var read = await admin.GetAsync($"/api/v1/agents/versions/{calleeVersion}");
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/agents/versions/{calleeVersion}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag?.Tag ?? "\"0000000000000000\"");
        Assert.Equal(HttpStatusCode.NoContent, (await approver.SendAsync(publish)).StatusCode);

        var (leadId, leadVersion) = await NewAgentAsync(admin, projectB);
        var pinned = await admin.PutAsync($"/api/v1/agents/versions/{leadVersion}/delegates/{calleeVersion}", null);
        Assert.Equal(HttpStatusCode.OK, pinned.StatusCode);

        var asAuthor = await author.GetAsync($"/api/v1/agents/{leadId}");
        Assert.Equal(HttpStatusCode.OK, asAuthor.StatusCode);
        var shown = (await asAuthor.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agent");
        Assert.Equal(0, shown.GetProperty("delegateCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("projectName").ValueKind);

        var asAdmin = (await (await admin.GetAsync($"/api/v1/agents/{leadId}")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agent");
        Assert.Equal(1, asAdmin.GetProperty("delegateCount").GetInt32());
        Assert.Equal(nameB, asAdmin.GetProperty("projectName").GetString());
    }

    /// <summary>Creates an agent (in a project, or tenant-wide when null) with a draft that has both schemas.</summary>
    /// <param name="client">The creator's client.</param>
    /// <param name="projectId">The project, or null.</param>
    /// <returns>The agent id and its draft version id.</returns>
    private static async Task<(Guid AgentId, Guid VersionId)> NewAgentAsync(HttpClient client, Guid? projectId)
    {
        var created = await client.PostAsJsonAsync("/api/v1/agents", new { projectId, name = "tst-agent-" + Guid.NewGuid().ToString("N")[..12], description = "Answers questions." });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agentId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agentId").GetGuid();
        var draft = await client.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(),
            maxToolCallsPerResponse = 3, maxToolCallsPerNode = 9, inputSchemaJson = InputSchema, outputSchemaJson = OutputSchema,
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        return (agentId, (await draft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agentVersionId").GetGuid());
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
