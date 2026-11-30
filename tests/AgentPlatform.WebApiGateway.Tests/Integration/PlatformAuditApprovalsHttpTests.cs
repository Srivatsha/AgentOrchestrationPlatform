// File: PlatformAuditApprovalsHttpTests.cs
// build-platform-audit QA-02: the approval routes' audit over the REAL Platform API host (trusting a generated Runner service key, as PrincipalKindHttpTests
// does), real database personas and the real audit store. Proven here:
//   1. the Runner's service token creating a task (POST /internal/v1/approval-tasks) writes exactly one approvals.task.assigned row: Service principal,
//      RunId, the taskId attribute, no persona, and no trace of the assignee rule text;
//   2. cancel-for-run writes one approvals.task.cancelled-for-run row with closed = the number of tasks it closed;
//   3. a user resolving Approved with a hostile comment (a secret-shaped key and an e-mail address) writes one Granted approvals.task.resolved row with
//      the decision and the taskId, and the comment appears nowhere;
//   4. a second resolve of the same task is refused (409) with a Denied row;
//   5. the Gateway's /api/v1/approvals route writes the type exactly once.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the approval, session-first-seen and export proofs read one user's activity in one
// tenant, so the tenant is exclusive, and every audit read stays scoped by the request's unique User-Agent marker.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The approval routes' audit; see this file's header.</summary>
public sealed class PlatformAuditApprovalsHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string ServiceIssuer = "agentplatform-agent-runner";
    private const string ServiceAudience = "agentplatform-platform-api-internal";
    private const string HostileComment = "approved, key sk-proj-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA, ask alice.smith@example.com";

    private readonly PrincipalKindHttpTests.PlatformFactory _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;

    /// <summary>Creates the class over the host trusting the generated Runner key.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public PlatformAuditApprovalsHttpTests(PrincipalKindHttpTests.PlatformFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant with one user per persona.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _t = _held.Tenant;
    }

    /// <summary>Releases the held tenant (runs, workflows and approval tasks are purged; the audit rows stay and every read is scoped by a unique User-Agent marker).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    private static string Marker() => "audit-approvals/" + Guid.NewGuid().ToString("N");

    /// <summary>A Runner service token for the tenant (signed with the generated key the host trusts).</summary>
    private string RunnerToken()
    {
        var claims = new[] { new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", _t.TenantId.ToString()), new Claim("token_use", "service") };
        var token = new JwtSecurityToken(ServiceIssuer, ServiceAudience, claims, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private HttpClient Runner(string marker)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", RunnerToken());
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    private async Task<HttpClient> UserAsync(string persona, string marker)
    {
        var client = await _t.ClientAsync(_factory, persona);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    /// <summary>Inserts a running run of the tenant (workflow, version and run history rows) and returns its id.</summary>
    private async Task<Guid> InsertRunAsync()
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt) VALUES (@W, @T, @N, 'audit approvals', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);";
        command.Parameters.AddWithValue("@W", w);
        command.Parameters.AddWithValue("@T", _t.TenantId);
        command.Parameters.AddWithValue("@N", $"audit-appr-{w:N}");
        command.Parameters.AddWithValue("@U", _t.Users["Admin"]);
        command.Parameters.AddWithValue("@V", v);
        command.Parameters.AddWithValue("@R", r);
        command.Parameters.AddWithValue("@Rs", r.ToString());
        await command.ExecuteNonQueryAsync();
        return r;
    }

    /// <summary>Creates a pending task for a run through the Runner's internal route; returns its id.</summary>
    private async Task<Guid> CreateTaskAsync(HttpClient runner, Guid run)
    {
        using var created = await runner.PostAsJsonAsync("/internal/v1/approval-tasks", new { runId = run, nodeId = "gate", assigneeRule = "role:Approver", slaWindowMinutes = 30 });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, created, "create approval task");
        return (await AuditFlows.JsonAsync(created)).GetProperty("approvalTaskId").GetGuid();
    }

    /// <summary>QA-02 (1) and (2): the Runner's create writes one assigned row (service principal, run, task id, no persona, no assignee rule text);
    /// cancel-for-run writes one row with the closed count.</summary>
    [Fact]
    public async Task RunnerCreateAndCancel_WriteOneRowEach()
    {
        var marker = Marker();
        var run = await InsertRunAsync();
        using var runner = Runner(marker);
        var task = await CreateTaskAsync(runner, run);
        using var cancelled = await runner.PostAsJsonAsync("/internal/v1/approval-tasks/cancel-for-run", new { runId = run });
        Assert.True(cancelled.IsSuccessStatusCode, "cancel-for-run: " + (int)cancelled.StatusCode);

        var rows = await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == "approvals.task.cancelled-for-run") && r.Any(x => x.EventType == "approvals.task.assigned"));
        var assigned = Assert.Single(rows, r => r.EventType == "approvals.task.assigned");
        Assert.Equal(("Granted", "Service", (Guid?)run, (Guid?)_t.TenantId), (assigned.Outcome, assigned.PrincipalType, assigned.RunId, assigned.TenantId));
        Assert.Equal("agent-runner", assigned.ClientId);
        Assert.Null(assigned.PersonaAtTime);
        Assert.Contains(task.ToString(), assigned.Attributes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("role:Approver", assigned.AllText, StringComparison.Ordinal);

        var closed = Assert.Single(rows, r => r.EventType == "approvals.task.cancelled-for-run");
        Assert.Equal(("Granted", "Service", (Guid?)run), (closed.Outcome, closed.PrincipalType, closed.RunId));
        Assert.Contains("\"closed\":1", closed.Attributes, StringComparison.Ordinal);
    }

    /// <summary>QA-02 (3), (4) and QA-04: a resolve with a hostile comment is one Granted row with decision and task id and no comment; a second resolve is Denied.</summary>
    [Fact]
    public async Task UserResolve_WithAHostileComment_IsOneGrantedRow_AndASecondResolveIsDenied()
    {
        var marker = Marker();
        var run = await InsertRunAsync();
        using var runner = Runner("audit-approvals-setup/" + Guid.NewGuid().ToString("N"));
        var task = await CreateTaskAsync(runner, run);
        using var approver = await UserAsync("Approver", marker);

        using var first = await approver.PostAsJsonAsync($"/api/v1/approval-tasks/{task}/resolve", new { decision = "Approved", comment = HostileComment });
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, first, "resolve");
        AuditFlows.FreshKey(approver);
        using var second = await approver.PostAsJsonAsync($"/api/v1/approval-tasks/{task}/resolve", new { decision = "Approved", comment = HostileComment });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var rows = (await AuditRows.WaitAsync(marker, r => r.Count(x => x.EventType == "approvals.task.resolved") >= 2)).Where(r => r.EventType == "approvals.task.resolved").ToList();
        Assert.Equal(2, rows.Count);
        var granted = Assert.Single(rows, r => r.Outcome == "Granted");
        Assert.Equal(("User", (Guid?)_t.TenantId, (Guid?)_t.Users["Approver"], "Approver"), (granted.PrincipalType, granted.TenantId, granted.UserId, granted.PersonaAtTime));
        Assert.Contains("\"decision\":\"Approved\"", granted.Attributes, StringComparison.Ordinal);
        Assert.Contains(task.ToString(), granted.Attributes, StringComparison.OrdinalIgnoreCase);
        var denied = Assert.Single(rows, r => r.Outcome == "Denied");
        Assert.Equal("CONFLICT", denied.ReasonCode);
        Assert.All(await AuditRows.ByUserAgentAsync(marker), r =>
        {
            Assert.DoesNotContain("sk-proj-", r.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain("alice.smith", r.AllText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ask ", r.AllText, StringComparison.Ordinal);
        });
    }

    /// <summary>QA-02 (5): the Gateway's /api/v1/approvals resolve route writes approvals.task.resolved exactly once.</summary>
    [Fact]
    public async Task GatewayResolveRoute_WritesTheTypeExactlyOnce()
    {
        var marker = Marker();
        var run = await InsertRunAsync();
        using var runner = Runner("audit-approvals-setup/" + Guid.NewGuid().ToString("N"));
        var task = await CreateTaskAsync(runner, run);
        using var approver = await UserAsync("Approver", marker);
        using var resolved = await approver.PostAsJsonAsync($"/api/v1/approvals/{task}/resolve", new { decision = "approved", comment = HostileComment });
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, resolved, "gateway resolve");

        await Task.Delay(500);
        var rows = (await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == "approvals.task.resolved"))).Where(r => r.EventType == "approvals.task.resolved").ToList();
        var row = Assert.Single(rows);
        Assert.Equal("Granted", row.Outcome);
        Assert.Contains(task.ToString(), row.Attributes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-proj-", row.AllText, StringComparison.Ordinal);
    }
}
