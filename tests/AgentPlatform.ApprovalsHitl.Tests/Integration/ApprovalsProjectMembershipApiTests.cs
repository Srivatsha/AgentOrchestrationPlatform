// File: ApprovalsProjectMembershipApiTests.cs
// The Approvals API's own project-membership enforcement (build-admin-users), through the real host, the
// real JWT validation and the real SqlProjectAccessPolicy against the real database: the direct routes
// (reachable on the Approvals port with the same user tokens as the Gateway) must not let a user who is
// neither a member of a task's project nor a tenant Admin resolve or read that task. A hidden task is
// indistinguishable from a missing one; list routes exclude it in the query; a task whose workflow has
// no project is unchanged; the Runner's service-token create path is not gated by membership.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;

using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;

using Xunit;

/// <summary>Project-membership tests of the Approvals API's user routes.</summary>
public sealed class ApprovalsProjectMembershipApiTests : IClassFixture<ApprovalsApiIntegrationTests.ApprovalsFactory>, IAsyncLifetime
{
    private const string UserKey = "dGVzdC11c2VyLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAwMQ==";
    private const string ServiceKey = "dGVzdC1zZXJ2aWNlLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAw";
    private const string UserIssuer = "https://webapi-gateway.local.agentplatform";
    private const string UserAudience = "agentplatform-console";
    private const string ServiceIssuer = "agentplatform-agent-runner";
    private const string ServiceAudience = "agentplatform-approvals-service";

    private readonly ApprovalsApiIntegrationTests.ApprovalsFactory _factory;

    private Guid _tenantId;
    private Guid _projectId;
    private Guid _hiddenWorkflowVersionId;
    private Guid _openWorkflowVersionId;
    private Guid _memberId;
    private Guid _nonMemberId;
    private Guid _adminId;

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real Approvals API host.</param>
    public ApprovalsProjectMembershipApiTests(ApprovalsApiIntegrationTests.ApprovalsFactory factory) => _factory = factory;

    /// <summary>Seeds a tenant, a project, a member Approver, a non-member Approver, an Admin, and a project-bound and an unassigned workflow.</summary>
    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        _tenantId = await TestSupport.SeedTenantAsync(connection, $"ApprovalsProj IT {Guid.NewGuid():N}");
        _memberId = await TestSupport.SeedUserAsync(connection, _tenantId, "Proj Member Approver");
        _nonMemberId = await TestSupport.SeedUserAsync(connection, _tenantId, "Proj NonMember Approver");
        _adminId = await TestSupport.SeedUserAsync(connection, _tenantId, "Proj Admin");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _memberId, "Approver");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _nonMemberId, "Approver");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _adminId, "Admin");

        _projectId = Guid.NewGuid();
        await ExecAsync(connection, "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", _projectId), ("@T", _tenantId), ("@N", $"hidden-{_projectId:N}"), ("@U", _adminId));
        await ExecAsync(connection, "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Approver';",
            ("@P", _projectId), ("@U", _memberId), ("@T", _tenantId));

        _hiddenWorkflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, _tenantId, $"ApprovalsProj hidden {Guid.NewGuid():N}");
        await ExecAsync(connection, "UPDATE d SET d.ProjectId = @P FROM registry.WorkflowDefinitions d JOIN registry.WorkflowVersions v ON v.WorkflowId = d.WorkflowId WHERE v.WorkflowVersionId = @V;",
            ("@P", _projectId), ("@V", _hiddenWorkflowVersionId));
        _openWorkflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, _tenantId, $"ApprovalsProj open {Guid.NewGuid():N}");
    }

    /// <inheritdoc />
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Executes one parameterized statement.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Mints a signed token.</summary>
    /// <param name="key">Base64 signing key.</param>
    /// <param name="issuer">Issuer.</param>
    /// <param name="audience">Audience.</param>
    /// <param name="tenantId">Tenant claim.</param>
    /// <param name="subject">Subject claim.</param>
    /// <param name="extra">Extra claims.</param>
    private static string Mint(string key, string issuer, string audience, Guid tenantId, string subject, params Claim[] extra)
    {
        var token = new JwtSecurityToken(
            issuer,
            audience,
            new[] { new Claim("sub", subject), new Claim("tenant_id", tenantId.ToString()) }.Concat(extra),
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>A client carrying a user token.</summary>
    /// <param name="userId">The user.</param>
    private HttpClient User(Guid userId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Mint(UserKey, UserIssuer, UserAudience, _tenantId, userId.ToString()));
        return client;
    }

    /// <summary>Creates a Pending task over a fresh run of the given workflow version through the service-token route (the Runner path).</summary>
    /// <param name="workflowVersionId">The workflow version.</param>
    private async Task<Guid> CreateTaskAsync(Guid workflowVersionId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var runId = await TestSupport.SeedRunHistoryAsync(connection, _tenantId, workflowVersionId);

        var service = _factory.CreateClient();
        service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            Mint(ServiceKey, ServiceIssuer, ServiceAudience, _tenantId, "service:agent-runner", new Claim("token_use", "service")));
        using var response = await service.PostAsJsonAsync("/api/v1/approval-tasks", new { runId, nodeId = "Gate", assigneeRule = "role:Approver", slaWindowMinutes = 60 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Created>())!.ApprovalTaskId;
    }

    private sealed record Created(Guid ApprovalTaskId);

    private sealed record Summary(Guid ApprovalTaskId);

    private sealed record Detail(Guid ApprovalTaskId, string Status);

    /// <summary>Posts a resolve.</summary>
    /// <param name="client">The caller.</param>
    /// <param name="taskId">The task.</param>
    private static Task<HttpResponseMessage> Resolve(HttpClient client, Guid taskId) =>
        client.PostAsJsonAsync($"/api/v1/approval-tasks/{taskId}/resolve", new { decision = "Approved", comment = "t" });

    /// <summary>Asserts two responses are identical in status and body.</summary>
    /// <param name="expected">The reference response (a missing task).</param>
    /// <param name="actual">The response under test (a hidden task).</param>
    private static async Task AssertSameAsync(HttpResponseMessage expected, HttpResponseMessage actual)
    {
        Assert.Equal(expected.StatusCode, actual.StatusCode);
        Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
    }

    /// <summary>A non-member Approver resolving a hidden-project task gets exactly the missing-task response, and the task stays pending.</summary>
    [Fact]
    public async Task NonMemberResolve_IsTheSameAsMissing_AndTheTaskStaysPending()
    {
        var taskId = await CreateTaskAsync(_hiddenWorkflowVersionId);
        var nonMember = User(_nonMemberId);

        using var hidden = await Resolve(nonMember, taskId);
        using var missing = await Resolve(nonMember, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        await AssertSameAsync(missing, hidden);
        using var read = await User(_adminId).GetAsync($"/api/v1/approval-tasks/{taskId}");
        Assert.Equal("Pending", (await read.Content.ReadFromJsonAsync<Detail>())!.Status);
    }

    /// <summary>A non-member reading a hidden-project task by id gets exactly the missing-task response.</summary>
    [Fact]
    public async Task NonMemberGetById_IsTheSameAsMissing()
    {
        var taskId = await CreateTaskAsync(_hiddenWorkflowVersionId);
        var nonMember = User(_nonMemberId);

        using var hidden = await nonMember.GetAsync($"/api/v1/approval-tasks/{taskId}");
        using var missing = await nonMember.GetAsync($"/api/v1/approval-tasks/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        await AssertSameAsync(missing, hidden);
    }

    /// <summary>/pending and /closed exclude a hidden-project task for a non-member, and show it to a member and to an Admin.</summary>
    [Fact]
    public async Task PendingAndClosed_ExcludeHiddenForNonMember_ButShowForMemberAndAdmin()
    {
        var pendingTask = await CreateTaskAsync(_hiddenWorkflowVersionId);
        var closedTask = await CreateTaskAsync(_hiddenWorkflowVersionId);
        using (var resolved = await Resolve(User(_memberId), closedTask))
        {
            Assert.Equal(HttpStatusCode.NoContent, resolved.StatusCode);
        }

        foreach (var (user, visible) in new[] { (_nonMemberId, false), (_memberId, true), (_adminId, true) })
        {
            var pending = await User(user).GetFromJsonAsync<List<Summary>>("/api/v1/approval-tasks/pending");
            var closed = await User(user).GetFromJsonAsync<List<Detail>>("/api/v1/approval-tasks/closed?limit=200");
            Assert.Equal(visible, pending!.Any(t => t.ApprovalTaskId == pendingTask));
            Assert.Equal(visible, closed!.Any(t => t.ApprovalTaskId == closedTask));
        }
    }

    /// <summary>A project member who is an assignee, and an Admin who is not a member, can each resolve the hidden-for-others task.</summary>
    [Fact]
    public async Task MemberAndAdmin_CanResolve()
    {
        var byMember = await CreateTaskAsync(_hiddenWorkflowVersionId);
        var byAdmin = await CreateTaskAsync(_hiddenWorkflowVersionId);

        using var memberResponse = await Resolve(User(_memberId), byMember);
        using var adminResponse = await Resolve(User(_adminId), byAdmin);

        Assert.Equal(HttpStatusCode.NoContent, memberResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, adminResponse.StatusCode);
    }

    /// <summary>A task whose workflow has no project is unchanged: a non-member assignee can still read, list and resolve it.</summary>
    [Fact]
    public async Task UnassignedWorkflowTask_IsUnchangedForNonMember()
    {
        var taskId = await CreateTaskAsync(_openWorkflowVersionId);
        var nonMember = User(_nonMemberId);

        var pending = await nonMember.GetFromJsonAsync<List<Summary>>("/api/v1/approval-tasks/pending");
        using var read = await nonMember.GetAsync($"/api/v1/approval-tasks/{taskId}");
        using var resolve = await Resolve(nonMember, taskId);

        Assert.Contains(pending!, t => t.ApprovalTaskId == taskId);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, resolve.StatusCode);
    }
}
