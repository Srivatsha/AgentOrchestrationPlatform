// File: ApprovalCountsHttpTests.cs
// Approval tab counts (GET /api/v1/approvals/counts) over the real Platform API host, the real in-process Approvals component and the
// real SQL database (no doubles). Proves, for the Inbox and Team counts: each equals the total of the matching list (same filters), a task
// of a project the caller cannot reach and another tenant's task are never counted, an Admin counts the tenant's tasks only, a
// persona without approvals.resolve gets 403, a service principal gets 403 and no token gets 401. The project link count is proven in
// ProjectConnectionLinksHttpTests (it needs that class's link seed). Queue step 16: every test holds the fixed Test Settings tenant (tenant T) and Test Isolation (the other tenant) through HeldTenants, so the whole-tenant counts see only the rows this test seeds; no tenant or user is created. A foreign project id is also tried as Acme Corp's Admin (read-only; nothing is written to Acme).
// Seed: tenant T has project A (Approver and Author are members) and project B (nobody is). Pending tasks: role:Approver in A (mine),
// user:<Author> in A (team only), role:Approver in B (hidden). A second tenant has its own project with a role:Approver task.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The approvals counts route over the real stack; see this file's header.</summary>
public sealed class ApprovalCountsHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private PersonaTenant _other = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public ApprovalCountsHttpTests(PrincipalKindHttpTests.PlatformFactory factory) => _factory = factory;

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
        await NewTaskAsync(_t, projectA, "role:Approver");
        await NewTaskAsync(_t, projectA, $"user:{_t.Users["Author"]}");
        await NewTaskAsync(_t, projectB, "role:Approver");
        await NewTaskAsync(_other, otherProject, "role:Approver");
    }

    /// <summary>Releases the held tenants (workflow, run and approval rows are purged and both tenants are reset).</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>A project member counts only what she can decide (1) and sees in Team (2); the hidden project and the other tenant add nothing; each count equals its list total.</summary>
    [Fact]
    public async Task Member_CountsEqualTheListTotals_ExcludingHiddenProjectAndOtherTenant()
    {
        var counts = await CountsAsync("Approver");
        Assert.Equal((1, 2, 0, 1), counts);
        Assert.Equal(counts.Inbox, await ListTotalAsync("Approver", "/api/v1/approvals?state=pending"));
        Assert.Equal(counts.Team, await ListTotalAsync("Approver", "/api/v1/approvals?scope=team"));
    }

    /// <summary>An Admin counts the whole tenant (3) and never the other tenant's task; counts equal the list totals.</summary>
    [Fact]
    public async Task Admin_CountsTheWholeTenant_NeverAnotherTenant()
    {
        var counts = await CountsAsync("Admin");
        Assert.Equal(3, counts.Inbox);
        Assert.Equal(3, counts.Team);
        Assert.Equal(counts.Inbox, await ListTotalAsync("Admin", "/api/v1/approvals?state=pending"));
        Assert.Equal(counts.Team, await ListTotalAsync("Admin", "/api/v1/approvals?scope=team"));
    }

    /// <summary>Another tenant's approver sees exactly their own tenant's single task: nothing of tenant T leaks into a count.</summary>
    [Fact]
    public async Task OtherTenant_SeesOnlyItsOwnTask()
    {
        using var client = await _other.ClientAsync(_factory, "Approver");
        using var response = await client.GetAsync("/api/v1/approvals/counts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, json.GetProperty("inbox").GetInt32());
        Assert.Equal(1, json.GetProperty("team").GetInt32());
    }

    /// <summary>The response carries exactly inbox, team, links and total, and is never cached.</summary>
    [Fact]
    public async Task Response_HasTheDocumentedShape_AndIsNotCached()
    {
        using var client = await _t.ClientAsync(_factory, "Approver");
        using var response = await client.GetAsync("/api/v1/approvals/counts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(new[] { "inbox", "links", "team", "total" }, json.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>A persona without approvals.resolve (Viewer, Author) is 403, a service principal is 403 and no token is 401.</summary>
    [Fact]
    public async Task ViewerAndServicePrincipalAreRefused_AnonymousIs401()
    {
        using var viewer = await _t.ClientAsync(_factory, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/approvals/counts")).StatusCode);

        using var author = await _t.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync("/api/v1/approvals/counts")).StatusCode);

        using var anonymous = await _t.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/approvals/counts")).StatusCode);

        var claims = new[] { new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", _t.TenantId.ToString()), new Claim("token_use", "service") };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256)));
        using var service = _factory.CreateClient();
        service.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync("/api/v1/approvals/counts")).StatusCode);
    }

    private async Task<(int Inbox, int Team, int Links, int Total)> CountsAsync(string persona)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync("/api/v1/approvals/counts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var j = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (j.GetProperty("inbox").GetInt32(), j.GetProperty("team").GetInt32(), j.GetProperty("links").GetInt32(), j.GetProperty("total").GetInt32());
    }

    private async Task<int> ListTotalAsync(string persona, string path)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("totalCount").GetInt32();
    }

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

    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant, string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", $"{label}-{id:N}"), ("@U", tenant.Users["Admin"]));
        return id;
    }

    private static Task AddMemberAsync(PersonaTenant tenant, Guid projectId, Guid userId, string roleName) =>
        ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", tenant.TenantId), ("@R", roleName));

    private static async Task NewTaskAsync(PersonaTenant tenant, Guid projectId, string rule)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid(), task = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'counts test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
              INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
              VALUES (@K, @R, 'gate', 'Pending', @Rule, DATEADD(hour, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@W", w), ("@T", tenant.TenantId), ("@N", $"counts-{w:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId),
            ("@V", v), ("@R", r), ("@Rs", r.ToString()), ("@K", task), ("@Rule", rule));
    }
}
