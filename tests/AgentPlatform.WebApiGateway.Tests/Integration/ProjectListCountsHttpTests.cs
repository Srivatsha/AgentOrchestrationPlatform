// File: ProjectListCountsHttpTests.cs
// build-console-polish: end-to-end proof, through the real Gateway host and the real SQL database, that GET /api/v1/projects
// returns per project workflowCount, memberCount, runs7d and status, additively (the old fields are still there).
// Seed (tenant T): project P1 with 2 live workflows and 1 deleted workflow, 2 members, and 3 runs (2 started now, 1 started
// 10 days ago); project P2 (the Author is not a member) with 1 workflow; an archived project P3 with 1 workflow. A second
// tenant has its own project with a workflow and a run, which must not appear or change any number.
// Access is the same as before: the Author sees only the projects of which they are a member; the Admin sees all active ones.

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Project list counts over the real stack; see this file's header.</summary>
public sealed class ProjectListCountsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private PersonaTenant _other = null!;
    private Guid _p1;
    private Guid _p2;
    private Guid _p3Archived;
    private Guid _otherProject;
    private TestSupport.IsolationLock _settingsLock = null!;
    private TestSupport.IsolationLock _isolationLock = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ProjectListCountsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>
    /// Locks the two fixed tenants whose whole project lists are counted (Test Isolation is the tenant under test, Test Settings the "other" tenant; always Settings
    /// first), then seeds the projects, the memberships, the workflows and the runs.
    /// </summary>
    public async Task InitializeAsync()
    {
        _settingsLock = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);
        _isolationLock = await TestSupport.IsolationLock.AcquireAsync();
        _t = await PersonaTenant.CreateIsolationAsync();
        _other = await PersonaTenant.CreateSettingsAsync();
        _p1 = await NewProjectAsync(_t, "P1", 1);
        _p2 = await NewProjectAsync(_t, "P2", 1);
        _p3Archived = await NewProjectAsync(_t, "P3", 2);
        _otherProject = await NewProjectAsync(_other, "O", 1);

        await AddMemberAsync(_t, _p1, _t.Users["Author"], "Author");
        await AddMemberAsync(_t, _p1, _t.Users["Admin"], "Approver");
        await AddMemberAsync(_t, _p3Archived, _t.Users["Author"], "Author");
        await AddMemberAsync(_other, _otherProject, _other.Users["Author"], "Author");

        var wf1 = await NewWorkflowAsync(_t, _p1, deleted: false);
        await NewWorkflowAsync(_t, _p1, deleted: false);
        await NewWorkflowAsync(_t, _p1, deleted: true);
        await NewRunAsync(_t, wf1, daysAgo: 0);
        await NewRunAsync(_t, wf1, daysAgo: 0);
        await NewRunAsync(_t, wf1, daysAgo: 10);
        await NewWorkflowAsync(_t, _p2, deleted: false);
        await NewWorkflowAsync(_t, _p3Archived, deleted: false);
        var otherWf = await NewWorkflowAsync(_other, _otherProject, deleted: false);
        await NewRunAsync(_other, otherWf, daysAgo: 0);
    }

    /// <summary>Removes the workflows and runs the test seeded and releases both locks (Isolation first); each lock's reset removes the projects and memberships.</summary>
    /// <returns>A task that completes when both locks are released.</returns>
    public async Task DisposeAsync()
    {
        try
        {
            await _isolationLock.DisposeAsync();
        }
        finally
        {
            await _settingsLock.DisposeAsync();
        }
    }

    /// <summary>A member sees only their projects, with correct counts, the status field, and the original fields still present.</summary>
    [Fact]
    public async Task Author_SeesOnlyMemberProjects_WithCorrectCounts()
    {
        var rows = await ListAsync("Author", "/api/v1/projects");
        Assert.Single(rows);
        var p1 = rows[_p1];
        Assert.Equal(2, p1.GetProperty("workflowCount").GetInt32());
        Assert.Equal(2, p1.GetProperty("memberCount").GetInt32());
        Assert.Equal(2, p1.GetProperty("runs7d").GetInt32());
        Assert.Equal("Active", p1.GetProperty("status").GetString());

        // Additive: the fields existing consumers read are unchanged.
        Assert.Equal("Active", p1.GetProperty("statusCode").GetString());
        Assert.True(p1.TryGetProperty("name", out _) && p1.TryGetProperty("createdAt", out _) && p1.TryGetProperty("description", out _));
    }

    /// <summary>An Admin sees every active project of the tenant (not the other tenant's), each with its own counts; a project with no runs reports zero.</summary>
    [Fact]
    public async Task Admin_SeesAllActiveProjects_NotOtherTenant()
    {
        var rows = await ListAsync("Admin", "/api/v1/projects");
        Assert.Equal(2, rows.Count);
        Assert.False(rows.ContainsKey(_otherProject));
        Assert.False(rows.ContainsKey(_p3Archived));
        Assert.Equal(1, rows[_p2].GetProperty("workflowCount").GetInt32());
        Assert.Equal(0, rows[_p2].GetProperty("memberCount").GetInt32());
        Assert.Equal(0, rows[_p2].GetProperty("runs7d").GetInt32());
        Assert.Equal(2, rows[_p1].GetProperty("runs7d").GetInt32());
    }

    /// <summary>The archived list reports status Archived and its own counts.</summary>
    [Fact]
    public async Task ArchivedList_ReportsArchivedStatusAndCounts()
    {
        var rows = await ListAsync("Admin", "/api/v1/projects?status=archived");
        Assert.Single(rows);
        var p3 = rows[_p3Archived];
        Assert.Equal("Archived", p3.GetProperty("status").GetString());
        Assert.Equal(1, p3.GetProperty("workflowCount").GetInt32());
        Assert.Equal(1, p3.GetProperty("memberCount").GetInt32());
    }

    /// <summary>The other tenant sees only its own project, with its own counts.</summary>
    [Fact]
    public async Task OtherTenant_SeesOnlyItsOwnProject()
    {
        using var client = await _other.ClientAsync(_factory, "Admin");
        using var response = await client.GetAsync("/api/v1/projects");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        // Test Settings keeps projects that published rows of other test projects pin (an immutable published tool refuses the project's delete), so the list is read for this test's own project:
        // it is there with its own counts, and none of the main tenant's projects is.
        var own = Assert.Single(rows, r => r.GetProperty("projectId").GetGuid() == _otherProject);
        Assert.Equal(1, own.GetProperty("workflowCount").GetInt32());
        Assert.Equal(1, own.GetProperty("runs7d").GetInt32());
        Assert.DoesNotContain(rows, r => new[] { _p1, _p2, _p3Archived }.Contains(r.GetProperty("projectId").GetGuid()));
        Assert.All(rows, r => Assert.Equal(_other.TenantId, r.GetProperty("tenantId").GetGuid()));
    }

    /// <summary>GETs the list as a persona of the main tenant and keys the rows by project id.</summary>
    /// <param name="persona">The persona.</param>
    /// <param name="path">The path.</param>
    private async Task<Dictionary<Guid, JsonElement>> ListAsync(string persona, string path)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        return root.EnumerateArray().ToDictionary(r => r.GetProperty("projectId").GetGuid(), r => r);
    }

    /// <summary>Executes one parameterized statement against the test database.</summary>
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

    /// <summary>Inserts a project of a tenant.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="label">A name prefix.</param>
    /// <param name="statusId">1 active, 2 archived.</param>
    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant, string label, byte statusId)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, @S, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", $"{label}-{id:N}"), ("@S", statusId), ("@U", tenant.Users["Admin"]));
        return id;
    }

    /// <summary>Adds a project member carrying the named persona.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The user.</param>
    /// <param name="roleName">The persona name.</param>
    private static Task AddMemberAsync(PersonaTenant tenant, Guid projectId, Guid userId, string roleName) =>
        ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", tenant.TenantId), ("@R", roleName));

    /// <summary>Inserts a workflow with one version in a project, optionally soft-deleted.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="deleted">Whether the workflow is soft-deleted.</param>
    /// <returns>The workflow version id (for runs).</returns>
    private static async Task<Guid> NewWorkflowAsync(PersonaTenant tenant, Guid projectId, bool deleted)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId, DeletedAt)
              VALUES (@W, @T, @N, 'counts test', @U, SYSUTCDATETIME(), @P, CASE WHEN @D = 1 THEN SYSUTCDATETIME() END);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", w), ("@T", tenant.TenantId), ("@N", $"counts-{w:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId), ("@V", v), ("@D", deleted ? 1 : 0));
        return v;
    }

    /// <summary>Inserts a run of a workflow version started some days ago.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="versionId">The workflow version.</param>
    /// <param name="daysAgo">How many days ago the run started.</param>
    private static Task NewRunAsync(PersonaTenant tenant, Guid versionId, int daysAgo)
    {
        var run = Guid.NewGuid();
        return ExecAsync(
            @"INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, DATEADD(day, -@Days, SYSUTCDATETIME()), NULL);",
            ("@R", run), ("@T", tenant.TenantId), ("@V", versionId), ("@Rs", run.ToString()), ("@Days", daysAgo));
    }
}
