// File: ApprovalsTeamScopeHttpTests.cs
// build-console-polish: end-to-end proof, through the real Gateway host, the real in-process Approvals component and the real SQL
// database (no doubles), of GET /api/v1/approvals?scope=mine|team.
//   - scope is parsed case-insensitively; missing or "mine" is today's behaviour; anything else is 400; "team" with state=resolved is 400.
//   - "team" adds the pending tasks of projects the caller can reach that are assigned to somebody else; it keeps the caller's own tasks.
//   - A task of a project the caller cannot reach never appears, and neither does another tenant's task.
// Seed: tenant T has project A (the Approver is a member) and project B (nobody is). Pending tasks: role:Approver in A (mine),
// user:<Author> in A (team only), role:Approver in B (hidden). A second tenant has its own project with a role:Approver task.
// Queue step 16: every test holds the fixed Test Settings tenant (tenant T) and Test Isolation (the second tenant) through HeldTenants (InitializeAsync and DisposeAsync): the team inbox counts every
// pending task of the tenant (the paging test expects exactly two), so the tenants must hold no other test's tasks.

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Approvals inbox scope (mine and team) over the real stack; see this file's header.</summary>
public sealed class ApprovalsTeamScopeHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private PersonaTenant _other = null!;
    private Guid _mineA;
    private Guid _teamOnlyA;
    private Guid _hiddenB;
    private Guid _otherTenantTask;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ApprovalsTeamScopeHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds both tenants, the projects, the memberships and the pending tasks.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _t = _held.Tenant;
        _other = _held.Other!;
        var projectA = await NewProjectAsync(_t, "A");
        var projectB = await NewProjectAsync(_t, "B");
        var otherProject = await NewProjectAsync(_other, "O");
        await AddMemberAsync(_t, projectA, _t.Users["Approver"], "Approver");
        await AddMemberAsync(_t, projectA, _t.Users["Author"], "Author");
        await AddMemberAsync(_other, otherProject, _other.Users["Approver"], "Approver");

        _mineA = await NewTaskAsync(_t, projectA, "role:Approver");
        _teamOnlyA = await NewTaskAsync(_t, projectA, $"user:{_t.Users["Author"]}");
        _hiddenB = await NewTaskAsync(_t, projectB, "role:Approver");
        _otherTenantTask = await NewTaskAsync(_other, otherProject, "role:Approver");
    }

    /// <summary>Releases the held tenants (workflow, run and approval rows are purged and both tenants are reset).</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>No scope and scope=mine behave identically: only the caller's own task, none of the others.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("&scope=mine")]
    [InlineData("&scope=MINE")]
    public async Task Mine_IsTheDefault_AndShowsOnlyTheCallersTasks(string suffix)
    {
        var ids = await ListIdsAsync("Approver", "/api/v1/approvals?state=pending" + suffix);
        Assert.Contains(_mineA, ids);
        Assert.DoesNotContain(_teamOnlyA, ids);
        Assert.DoesNotContain(_hiddenB, ids);
        Assert.DoesNotContain(_otherTenantTask, ids);
    }

    /// <summary>scope=team adds the other assignee's task in the reachable project, keeps the caller's own, and excludes the unreachable project and the other tenant.</summary>
    [Fact]
    public async Task Team_AddsReachableProjectTasksOfOthers_ExcludesUnreachableProjectAndOtherTenant()
    {
        var reply = await GetAsync("Approver", "/api/v1/approvals?scope=team");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var ids = reply.Json.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("taskId").GetGuid()).ToList();
        Assert.Contains(_mineA, ids);
        Assert.Contains(_teamOnlyA, ids);
        Assert.DoesNotContain(_hiddenB, ids);
        Assert.DoesNotContain(_otherTenantTask, ids);
        Assert.Equal(ids.Count, reply.Json.GetProperty("totalCount").GetInt32());
    }

    /// <summary>The team list is paged in the query: page size 1 yields one row with the full total.</summary>
    [Fact]
    public async Task Team_IsPaged()
    {
        var reply = await GetAsync("Approver", "/api/v1/approvals?scope=team&page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(1, reply.Json.GetProperty("items").GetArrayLength());
        Assert.Equal(2, reply.Json.GetProperty("totalCount").GetInt32());
    }

    /// <summary>An Admin's team view of its own tenant holds the tenant's tasks and still never another tenant's.</summary>
    [Fact]
    public async Task Team_ForAdmin_NeverIncludesAnotherTenant()
    {
        var ids = await ListIdsAsync("Admin", "/api/v1/approvals?scope=team");
        Assert.Contains(_mineA, ids);
        Assert.Contains(_hiddenB, ids);
        Assert.DoesNotContain(_otherTenantTask, ids);
    }

    /// <summary>An unknown scope is 400, and so is team combined with the resolved state.</summary>
    [Theory]
    [InlineData("/api/v1/approvals?scope=everyone")]
    [InlineData("/api/v1/approvals?scope=team&state=resolved")]
    public async Task InvalidScopeOrCombination_Is400(string path)
    {
        var reply = await GetAsync("Approver", path);
        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
    }

    private sealed record Reply(HttpStatusCode Status, JsonElement Json);

    /// <summary>GETs a path as a persona and returns the task ids of the items.</summary>
    /// <param name="persona">The persona.</param>
    /// <param name="path">The path.</param>
    private async Task<List<Guid>> ListIdsAsync(string persona, string path)
    {
        var reply = await GetAsync(persona, path);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Json.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("taskId").GetGuid()).ToList();
    }

    /// <summary>GETs a path as a persona of the main throwaway tenant.</summary>
    /// <param name="persona">The persona.</param>
    /// <param name="path">The path.</param>
    private async Task<Reply> GetAsync(string persona, string path)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.TrimStart().StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new Reply(response.StatusCode, json);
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
    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant, string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", $"{label}-{id:N}"), ("@U", tenant.Users["Admin"]));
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

    /// <summary>Inserts a workflow in a project with a Running run and one Pending approval task.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="projectId">The workflow's project.</param>
    /// <param name="rule">The task's assignee rule.</param>
    /// <returns>The task id.</returns>
    private static async Task<Guid> NewTaskAsync(PersonaTenant tenant, Guid projectId, string rule)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid(), task = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'team scope test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
              INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
              VALUES (@K, @R, 'gate', 'Pending', @Rule, DATEADD(hour, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@W", w), ("@T", tenant.TenantId), ("@N", $"teamscope-{w:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId),
            ("@V", v), ("@R", r), ("@Rs", r.ToString()), ("@K", task), ("@Rule", rule));
        return task;
    }
}
