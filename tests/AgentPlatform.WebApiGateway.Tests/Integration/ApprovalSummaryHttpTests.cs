// File: ApprovalSummaryHttpTests.cs
// The approvals summary (GET /api/v1/approvals/summary?projectId=&since=) and the list filters it feeds (projectId, sla, since on GET /api/v1/approvals), over the real
// Platform API host, the real in-process Approvals component and the real SQL database (no doubles). Proves: each card number equals the total of the list it opens
// (Inbox, Overdue = sla=overdue, Due in 24 h = sla=due24h, Completed = state=resolved&since); the project filter scopes every number; an unreachable, foreign-tenant or missing
// project id is one identical 404; the week boundary (decided exactly at the window start counts, one second earlier does not, cancelled tasks never do); the average is
// null with zero items; a different "since" (the user's time zone) changes the window; bad parameters are 400; 401/403 as for the sibling routes.
// Queue step 16: every test holds the fixed Test Settings tenant (tenant T) and Test Isolation (the other tenant) through HeldTenants, so the whole-tenant counts see only the rows this test seeds; no tenant or user is created. A foreign project id is also tried as Acme Corp's Admin (read-only; nothing is written to Acme).
// Seed (tenant T, Approver is a member of A and C, not B; all tasks assigned to role:Approver): A has pending overdue, due in 3 h and due in 48 h; C has pending due in 5 h;
// B has a pending overdue task (hidden); A also holds a task decided at the window start (created 3 h earlier), one decided 1 h after it (created 1 h earlier), one decided
// one second before it, and one cancelled. A second tenant has its own project.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The approvals summary and list filters over the real stack; see this file's header.</summary>
public sealed class ApprovalSummaryHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private PersonaTenant _other = null!;
    private Guid _a;
    private Guid _b;
    private Guid _c;
    private Guid _foreign;
    private DateTime _since;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public ApprovalSummaryHttpTests(PrincipalKindHttpTests.PlatformFactory factory) => _factory = factory;

    /// <summary>Seeds the tenants, projects, memberships and tasks described in the header.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _t = _held.Tenant;
        _other = _held.Other!;
        _a = await NewProjectAsync(_t, "A");
        _b = await NewProjectAsync(_t, "B");
        _c = await NewProjectAsync(_t, "C");
        _foreign = await NewProjectAsync(_other, "F");
        await AddMemberAsync(_t, _a, _t.Users["Approver"], "Approver");
        await AddMemberAsync(_t, _c, _t.Users["Approver"], "Approver");
        _since = DateTime.UtcNow.AddDays(-2);
        _since = new DateTime(_since.Year, _since.Month, _since.Day, _since.Hour, _since.Minute, _since.Second, DateTimeKind.Utc);

        await NewTaskAsync(_t, _a, slaHours: -2);
        await NewTaskAsync(_t, _a, slaHours: 3);
        await NewTaskAsync(_t, _a, slaHours: 48);
        await NewTaskAsync(_t, _c, slaHours: 5);
        await NewTaskAsync(_t, _b, slaHours: -1);
        await NewTaskAsync(_t, _a, status: "Resolved", createdAt: _since.AddHours(-3), resolvedAt: _since); // exactly at the window start: counts (10 800 s)
        await NewTaskAsync(_t, _a, status: "Resolved", createdAt: _since.AddHours(-1), resolvedAt: _since.AddHours(1)); // 7 200 s
        await NewTaskAsync(_t, _a, status: "Resolved", createdAt: _since.AddHours(-5), resolvedAt: _since.AddSeconds(-1)); // one second before: does not count
        await NewTaskAsync(_t, _a, status: "Cancelled", createdAt: _since.AddHours(-1), resolvedAt: _since.AddHours(1)); // cancelled: never "decided"
        await NewTaskAsync(_other, _foreign, slaHours: -1);
    }

    /// <summary>Releases the held tenants (workflow, run and approval rows are purged and both tenants are reset).</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>All projects: the member's numbers (B and the other tenant add nothing), the average over the two decisions in the window, and each card equals its list.</summary>
    [Fact]
    public async Task AllProjects_NumbersEqualTheFilteredLists()
    {
        var s = await SummaryAsync("Approver", null);
        Assert.Equal((4, 4, 1, 2, 2, 9000d), (s.Inbox, s.Team, s.Overdue, s.DueSoon, s.Completed, s.Average));
        Assert.Equal(s.Inbox, await TotalAsync("Approver", "/api/v1/approvals?state=pending"));
        Assert.Equal(s.Team, await TotalAsync("Approver", "/api/v1/approvals?scope=team"));
        Assert.Equal(s.Overdue, await TotalAsync("Approver", "/api/v1/approvals?state=pending&sla=overdue"));
        Assert.Equal(s.DueSoon, await TotalAsync("Approver", "/api/v1/approvals?state=pending&sla=due24h"));
        Assert.Equal(s.Completed, await TotalAsync("Approver", $"/api/v1/approvals?state=resolved&since={Uri.EscapeDataString(_since.ToString("O"))}"));
    }

    /// <summary>One project scopes every number and the lists it opens; a project with no decisions has a null average.</summary>
    [Fact]
    public async Task ProjectFilter_ScopesCardsAndLists_AndEmptyAverageIsNull()
    {
        var a = await SummaryAsync("Approver", _a);
        Assert.Equal((3, 1, 1, 2), (a.Inbox, a.Overdue, a.DueSoon, a.Completed));
        Assert.Equal(a.Inbox, await TotalAsync("Approver", $"/api/v1/approvals?state=pending&projectId={_a}"));
        Assert.Equal(a.Overdue, await TotalAsync("Approver", $"/api/v1/approvals?state=pending&sla=overdue&projectId={_a}"));
        Assert.Equal(a.Completed, await TotalAsync("Approver", $"/api/v1/approvals?state=resolved&projectId={_a}&since={Uri.EscapeDataString(_since.ToString("O"))}"));

        var c = await SummaryAsync("Approver", _c);
        Assert.Equal((1, 0, 1, 0), (c.Inbox, c.Overdue, c.DueSoon, c.Completed));
        Assert.Null(c.Average);
    }

    /// <summary>A later window start (a time zone further east or a later week) leaves out the decision made exactly at the earlier start.</summary>
    [Fact]
    public async Task WindowStart_FollowsTheSinceInstant()
    {
        var later = await SummaryAsync("Approver", null, _since.AddSeconds(1));
        Assert.Equal(1, later.Completed);
        Assert.Equal(7200d, later.Average);
        var exact = await SummaryAsync("Approver", null, _since);
        Assert.Equal(2, exact.Completed);
        var earlier = await SummaryAsync("Approver", null, _since.AddSeconds(-1));
        Assert.Equal(3, earlier.Completed);
    }

    /// <summary>A project the caller cannot reach, another tenant's project and a missing one are the same 404, on the summary and on the list.</summary>
    [Fact]
    public async Task UnreachableForeignAndMissingProject_AreTheSame404()
    {
        var since = Uri.EscapeDataString(_since.ToString("O"));
        string? first = null;
        foreach (var project in new[] { _b, _foreign, Guid.NewGuid() })
        {
            var summary = await GetAsync("Approver", $"/api/v1/approvals/summary?projectId={project}&since={since}");
            var list = await GetAsync("Approver", $"/api/v1/approvals?projectId={project}");
            Assert.Equal(HttpStatusCode.NotFound, summary.Status);
            Assert.Equal(HttpStatusCode.NotFound, list.Status);
            var title = JsonDocument.Parse(summary.Body).RootElement.GetProperty("title").GetString();
            first ??= title;
            Assert.Equal(first, title);
        }
    }

    /// <summary>A tenant Admin gets the same 404 for another tenant's project and a missing project (the Admin passes the access check, so the project lookup decides).</summary>
    [Fact]
    public async Task Admin_ForeignAndMissingProject_AreTheSame404()
    {
        var since = Uri.EscapeDataString(_since.ToString("O"));
        var foreign = await GetAsync("Admin", $"/api/v1/approvals/summary?projectId={_foreign}&since={since}");
        var missing = await GetAsync("Admin", $"/api/v1/approvals/summary?projectId={Guid.NewGuid()}&since={since}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal(JsonDocument.Parse(foreign.Body).RootElement.GetProperty("title").GetString(), JsonDocument.Parse(missing.Body).RootElement.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("Admin", $"/api/v1/approvals?projectId={_foreign}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Admin", $"/api/v1/approvals/summary?projectId={_b}&since={since}")).Status); // an existing project of the Admin's own tenant is fine

        // Cross-tenant, as Acme Corp's Admin (read-only: nothing is written to Acme): tenant T's project is the same 404 as a missing one.
        var acme = PersonaTenant.ForUsers(FixedTestData.AcmeCorp, new Dictionary<string, Guid> { ["Admin"] = FixedTestData.Users.AcmeAdmin });
        using var acmeAdmin = await acme.ClientAsync(_factory, "Admin");
        using var acmeForeign = await acmeAdmin.GetAsync($"/api/v1/approvals/summary?projectId={_a}&since={since}");
        using var acmeMissing = await acmeAdmin.GetAsync($"/api/v1/approvals/summary?projectId={Guid.NewGuid()}&since={since}");
        Assert.Equal(HttpStatusCode.NotFound, acmeForeign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, acmeMissing.StatusCode);
        Assert.Equal(JsonDocument.Parse(await acmeForeign.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString(), JsonDocument.Parse(await acmeMissing.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
    }

    /// <summary>Bad parameters are 400: a missing, invalid or far-future since; an unknown sla; sla on the completed list; since on the pending list.</summary>
    [Theory]
    [InlineData("/api/v1/approvals/summary")]
    [InlineData("/api/v1/approvals/summary?since=not-a-date")]
    [InlineData("/api/v1/approvals/summary?since=2999-01-01T00:00:00Z")]
    [InlineData("/api/v1/approvals?sla=whenever")]
    [InlineData("/api/v1/approvals?state=resolved&sla=overdue")]
    [InlineData("/api/v1/approvals?state=pending&since=2026-11-23T00:00:00Z")]
    public async Task BadParameters_Are400(string path)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("Approver", path)).Status);
    }

    /// <summary>The response carries exactly the documented members and is never cached; a Viewer and a service principal are 403 and no token is 401.</summary>
    [Fact]
    public async Task Shape_AndRefusals()
    {
        var since = Uri.EscapeDataString(_since.ToString("O"));
        var ok = await GetAsync("Approver", $"/api/v1/approvals/summary?since={since}");
        var members = JsonDocument.Parse(ok.Body).RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "averageDecisionSeconds", "completedCount", "dueSoon", "inbox", "links", "overdue", "team", "total" }, members);

        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("Viewer", $"/api/v1/approvals/summary?since={since}")).Status);
        using var anonymous = await _t.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/approvals/summary?since={since}")).StatusCode);
        var claims = new[] { new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", _t.TenantId.ToString()), new Claim("token_use", "service") };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256)));
        using var service = _factory.CreateClient();
        service.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync($"/api/v1/approvals/summary?since={since}")).StatusCode);
    }

    private sealed record Reply(HttpStatusCode Status, string Body);

    private sealed record Summary(int Inbox, int Team, int Overdue, int DueSoon, int Completed, double? Average);

    private async Task<Reply> GetAsync(string persona, string path)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync(path);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<int> TotalAsync(string persona, string path)
    {
        var reply = await GetAsync(persona, path);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return JsonDocument.Parse(reply.Body).RootElement.GetProperty("totalCount").GetInt32();
    }

    private async Task<Summary> SummaryAsync(string persona, Guid? project, DateTime? since = null)
    {
        var path = $"/api/v1/approvals/summary?since={Uri.EscapeDataString((since ?? _since).ToString("O"))}" + (project is null ? string.Empty : $"&projectId={project}");
        var reply = await GetAsync(persona, path);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var j = JsonDocument.Parse(reply.Body).RootElement;
        var avg = j.GetProperty("averageDecisionSeconds");
        return new Summary(j.GetProperty("inbox").GetInt32(), j.GetProperty("team").GetInt32(), j.GetProperty("overdue").GetInt32(), j.GetProperty("dueSoon").GetInt32(),
            j.GetProperty("completedCount").GetInt32(), avg.ValueKind == JsonValueKind.Null ? null : avg.GetDouble());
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

    private static async Task NewTaskAsync(PersonaTenant tenant, Guid projectId, int slaHours = 1, string status = "Pending", DateTime? createdAt = null, DateTime? resolvedAt = null)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid(), task = Guid.NewGuid();
        var created = createdAt ?? DateTime.UtcNow.AddHours(-1);
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'summary test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
              INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedBy, Decision, ResolvedAt, CreatedAt)
              VALUES (@K, @R, 'gate', @S, 'role:Approver', DATEADD(hour, @H, SYSUTCDATETIME()), @RB, @D, @RA, @C);",
            ("@W", w), ("@T", tenant.TenantId), ("@N", $"summary-{w:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId),
            ("@V", v), ("@R", r), ("@Rs", r.ToString()), ("@K", task), ("@S", status), ("@H", slaHours), ("@C", created),
            ("@RB", status == "Resolved" ? tenant.Users["Approver"] : DBNull.Value), ("@D", status == "Resolved" ? "Approved" : DBNull.Value), ("@RA", (object?)resolvedAt ?? DBNull.Value));
    }
}
