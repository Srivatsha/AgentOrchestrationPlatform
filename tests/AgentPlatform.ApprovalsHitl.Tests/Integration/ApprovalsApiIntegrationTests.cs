// File: ApprovalsApiIntegrationTests.cs
// The Approvals API (component-technical-specification.md section 22) exercised end to end through
// its real host: real JWT bearer validation for BOTH token families, the real authorization policies,
// real tenant resolution, the real endpoints and the real EF stores against the shared database.
// There is no test-only authentication handler and no injected principal - every call carries a
// genuinely signed token, exactly as the Gateway (user tokens) and the Runner (service tokens) send.
//
// What this file pins (the Definition of Done items that live in this service):
//   - C5: the Runner's service token can create tasks and close a run's tasks but cannot resolve,
//     read or list them; a user token cannot call the service-only routes; the two keys and audiences
//     are separate (a user-key token claiming the service audience, and the reverse, are refused).
//   - A forged resolver id in the request body is ignored: the resolver is the token's subject.
//   - A user who is not an assignee is refused (403); another tenant's task is a 404, identical to a
//     task that never existed; no token is 401.
//   - Two simultaneous resolves through the HTTP API give one 204 and one 409.
//   - Cancel-for-run closes only that run's Pending tasks as Cancelled; a later resolve is a 409.
//   - The real DurableTaskApprovalEventPublisher raises a real DTF event for a real instance.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;

using DurableTask.Core;
using DurableTask.SqlServer;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using Xunit;

/// <summary>End-to-end tests of the Approvals API host - see this file's own header.</summary>
public sealed class ApprovalsApiIntegrationTests : IClassFixture<ApprovalsApiIntegrationTests.ApprovalsFactory>, IAsyncLifetime
{
    // Fixed, publicly-visible, test-only keys (never real secrets). They differ, as the host requires.
    private const string UserKey = "dGVzdC11c2VyLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAwMQ==";
    private const string OtherSymmetricKey = "dGVzdC1zZXJ2aWNlLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAw";
    private const string UserIssuer = "https://webapi-gateway.local.agentplatform";
    private const string UserAudience = "agentplatform-console";
    private const string ServiceIssuer = ServiceTestTokens.Issuer;
    private const string ServiceAudience = ServiceTestTokens.Audience;
    private const string DtfSchema = "dtapprapitests";

    private readonly ApprovalsFactory _factory;

    private Guid _tenantId;
    private Guid _otherTenantId;
    private Guid _workflowVersionId;
    private Guid _approverId;
    private Guid _otherApproverId;
    private Guid _viewerId;
    private Guid _adminId;
    private Guid _foreignApproverId;

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real Approvals API host.</param>
    public ApprovalsApiIntegrationTests(ApprovalsFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Approvals API host with explicit, separate user and service keys and a private task hub schema.</summary>
    public sealed class ApprovalsFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // Environment variables, not ConfigureAppConfiguration or UseSetting: Program reads its signing keys
            // eagerly from builder.Configuration, and the Development appsettings file (which holds the dev
            // placeholder keys) would override either of those; environment variables are added after it.
            var settings = new Dictionary<string, string>
            {
                ["ConnectionStrings:Tenancy"] = TestSupport.ConnectionString,
                ["ConnectionStrings:ApprovalsHitl"] = TestSupport.ConnectionString,
                ["Jwt:Issuer"] = UserIssuer,
                ["Jwt:Audience"] = UserAudience,
                ["Jwt:SigningKeyBase64"] = UserKey,
                ["ServiceAuth:Issuer"] = ServiceIssuer,
                ["ServiceAuth:Audience"] = ServiceAudience,
                // The host receives only the PUBLIC half of a test-time RSA key (never a private or symmetric service key).
                ["ServiceAuth:PublicKeyPem"] = ServiceTestTokens.PublicPem,
                ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                ["ConnectionStrings:AssetsDatabase"] = TestSupport.ConnectionString,
                ["ConnectionStrings:AgentToolkitDatabase"] = TestSupport.ConnectionString,
                ["ConnectionStrings:AgentRuntimeDatabase"] = TestSupport.ConnectionString,
                ["DurableTask:TaskHubName"] = DtfSchema,
                ["DurableTask:SchemaName"] = DtfSchema,
            };
            foreach (var (key, value) in settings)
            {
                Environment.SetEnvironmentVariable(key.Replace(":", "__"), value);
            }

            // No real SMTP relay exists here, and every refused connection to port 25 costs seconds on Windows, which dominated this
            // suite (a task creation notifies every assignee). The host gets an in-memory transport: zero delay, same code path above it.
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices.ISmtpMailTransport>();
                services.AddSingleton<AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices.ISmtpMailTransport, InstantMailTransport>();
            });
        }
    }

    private IAsyncDisposable _hold = null!;

    /// <summary>Holds Test Settings and Test Isolation and seeds an approver, a second approver, a viewer, an admin and a foreign approver; creates the private task hub.</summary>
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync(withOther: true);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        _tenantId = await TestSupport.SeedTenantAsync(connection, "ApprovalsApi");
        _otherTenantId = await TestSupport.SeedOtherTenantAsync(connection);
        _workflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, _tenantId, $"ApprovalsApi IT Workflow {Guid.NewGuid():N}");
        _approverId = await TestSupport.SeedUserAsync(connection, _tenantId, "Api Approver");
        _otherApproverId = await TestSupport.SeedUserAsync(connection, _tenantId, "Api Approver Two");
        _viewerId = await TestSupport.SeedUserAsync(connection, _tenantId, "Api Viewer");
        _adminId = await TestSupport.SeedUserAsync(connection, _tenantId, "Api Admin");
        _foreignApproverId = await TestSupport.SeedUserAsync(connection, _otherTenantId, "Foreign Approver");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _approverId, "Approver");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _otherApproverId, "Approver");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _viewerId, "Viewer");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _adminId, "Admin");
        await TestSupport.GrantRoleAsync(connection, _otherTenantId, _foreignApproverId, "Approver");

        await new SqlOrchestrationService(new SqlOrchestrationServiceSettings(TestSupport.ConnectionString, DtfSchema, DtfSchema))
            .CreateIfNotExistsAsync();
    }

    /// <summary>Releases the tenant holds, which purge the runs and tasks the test made.</summary>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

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

    private string UserToken(Guid userId, Guid? tenantId = null) => Mint(UserKey, UserIssuer, UserAudience, tenantId ?? _tenantId, userId.ToString());

    private string ServiceToken(Guid? tenantId = null) => ServiceTestTokens.Mint(tenantId ?? _tenantId);

    private HttpClient Client(string? token)
    {
        var client = _factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private async Task<Guid> NewRunAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        return await TestSupport.SeedRunHistoryAsync(connection, _tenantId, _workflowVersionId);
    }

    /// <summary>Creates a Pending task for <paramref name="runId"/> through the real route, as the Runner would.</summary>
    private async Task<Guid> CreateTaskAsync(Guid runId, string nodeId = "Gate")
    {
        using var response = await Client(ServiceToken()).PostAsJsonAsync("/internal/v1/approval-tasks", new { runId, nodeId, assigneeRule = "role:Approver", slaWindowMinutes = 60 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Created>())!.ApprovalTaskId;
    }

    private sealed record Created(Guid ApprovalTaskId);

    private sealed record Detail(Guid ApprovalTaskId, string Status, Guid? ResolvedBy, string? Decision);

    private async Task<Detail> ReadAsync(Guid taskId)
    {
        using var response = await Client(UserToken(_approverId)).GetAsync($"/api/v1/approval-tasks/{taskId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Detail>())!;
    }

    private static Task<HttpResponseMessage> Resolve(HttpClient client, Guid taskId, string decision, object? extra = null) =>
        client.PostAsJsonAsync($"/api/v1/approval-tasks/{taskId}/resolve", extra ?? new { decision, comment = "from the test" });

    // --- authentication and token separation (C5) -------------------------------------------------

    /// <summary>No token at all is 401 on every route.</summary>
    [Theory]
    [InlineData("POST", "/internal/v1/approval-tasks")]
    [InlineData("POST", "/internal/v1/approval-tasks/cancel-for-run")]
    [InlineData("POST", "/api/v1/approval-tasks/00000000-0000-0000-0000-000000000001/resolve")]
    [InlineData("GET", "/api/v1/approval-tasks/00000000-0000-0000-0000-000000000001")]
    [InlineData("GET", "/api/v1/approval-tasks/pending")]
    [InlineData("GET", "/api/v1/approval-tasks/closed")]
    public async Task NoToken_Is401(string method, string path)
    {
        using var response = await Client(null).SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "POST" ? JsonContent.Create(new { }) : null });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>A repeated create for the same run and node (an activity delivered twice) returns the same pending task, through the real API and database.</summary>
    [Fact]
    public async Task Create_RepeatedForTheSameGate_ReturnsTheSamePendingTask()
    {
        var runId = await NewRunAsync();

        var first = await CreateTaskAsync(runId);
        var second = await CreateTaskAsync(runId);

        Assert.Equal(first, second);
        var pending = await Client(UserToken(_approverId)).GetFromJsonAsync<List<Created2>>("/api/v1/approval-tasks/pending");
        Assert.Single(pending!, t => t.ApprovalTaskId == first);
    }

    /// <summary>The Runner's service token cannot resolve, read or list tasks, and a refused resolve changes nothing.</summary>
    [Fact]
    public async Task ServiceToken_CannotResolveReadOrList()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());
        var service = Client(ServiceToken());

        using var resolve = await Resolve(service, taskId, "Approved");
        using var read = await service.GetAsync($"/api/v1/approval-tasks/{taskId}");
        using var pending = await service.GetAsync("/api/v1/approval-tasks/pending");
        using var closed = await service.GetAsync("/api/v1/approval-tasks/closed");

        foreach (var response in new[] { resolve, read, pending, closed })
        {
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"Expected a refusal, got {(int)response.StatusCode}.");
        }

        Assert.Equal("Pending", (await ReadAsync(taskId)).Status);
    }

    /// <summary>A user token cannot create tasks or close a run's tasks - those routes are the Runner's alone.</summary>
    [Fact]
    public async Task UserToken_CannotCallServiceOnlyRoutes()
    {
        var runId = await NewRunAsync();
        var taskId = await CreateTaskAsync(runId);
        var user = Client(UserToken(_approverId));

        using var create = await user.PostAsJsonAsync("/internal/v1/approval-tasks", new { runId, nodeId = "Gate", assigneeRule = "role:Approver", slaWindowMinutes = 60 });
        using var cancel = await user.PostAsJsonAsync("/internal/v1/approval-tasks/cancel-for-run", new { runId });

        foreach (var response in new[] { create, cancel })
        {
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"Expected a refusal, got {(int)response.StatusCode}.");
        }

        Assert.Equal("Pending", (await ReadAsync(taskId)).Status);
    }

    /// <summary>The key families are separate: a token signed with the user key but claiming the service audience, and a service-signed token presented as a user token, are both refused.</summary>
    [Fact]
    public async Task CrossSignedTokens_AreRefused()
    {
        var runId = await NewRunAsync();
        var userKeyServiceAudience = Mint(UserKey, ServiceIssuer, ServiceAudience, _tenantId, "agent-runner", new Claim("token_use", "service"));
        var serviceKeyUserAudience = ServiceTestTokens.MintClaiming(UserIssuer, UserAudience, _tenantId, _approverId.ToString());

        using var forgedService = await Client(userKeyServiceAudience).PostAsJsonAsync("/internal/v1/approval-tasks", new { runId, nodeId = "Gate", assigneeRule = "role:Approver", slaWindowMinutes = 60 });
        using var forgedUser = await Client(serviceKeyUserAudience).GetAsync("/api/v1/approval-tasks/pending");

        Assert.Equal(HttpStatusCode.Unauthorized, forgedService.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, forgedUser.StatusCode);
    }

    /// <summary>A user token that merely carries a token_use=service claim is still not a service token.</summary>
    [Fact]
    public async Task UserToken_WithServiceClaim_IsNotAServiceToken()
    {
        var runId = await NewRunAsync();
        var token = Mint(UserKey, UserIssuer, UserAudience, _tenantId, _approverId.ToString(), new Claim("token_use", "service"));

        using var response = await Client(token).PostAsJsonAsync("/internal/v1/approval-tasks", new { runId, nodeId = "Gate", assigneeRule = "role:Approver", slaWindowMinutes = 60 });

        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }

    // --- resolving ---------------------------------------------------------------------------------

    /// <summary>The resolver recorded is the token's subject; a forged resolver id in the body is ignored.</summary>
    [Fact]
    public async Task Resolve_UsesTheTokenSubject_NotAForgedBodyField()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        using var response = await Resolve(Client(UserToken(_approverId)), taskId, "Approved",
            new { decision = "Approved", comment = "ok", resolverUserId = _otherApproverId, resolvedBy = _otherApproverId, resolver = _otherApproverId });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var detail = await ReadAsync(taskId);
        Assert.Equal("Resolved", detail.Status);
        Assert.Equal("Approved", detail.Decision);
        Assert.Equal(_approverId, detail.ResolvedBy);
    }

    /// <summary>A rejection is recorded as Rejected.</summary>
    [Fact]
    public async Task Resolve_Rejected_IsRecorded()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        using var response = await Resolve(Client(UserToken(_approverId)), taskId, "Rejected");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var detail = await ReadAsync(taskId);
        Assert.Equal("Resolved", detail.Status);
        Assert.Equal("Rejected", detail.Decision);
    }

    /// <summary>A user who is not an assignee gets 403 and the task stays Pending.</summary>
    [Fact]
    public async Task Resolve_ByANonAssignee_Is403_AndChangesNothing()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        using var response = await Resolve(Client(UserToken(_viewerId)), taskId, "Approved");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Pending", (await ReadAsync(taskId)).Status);
    }

    /// <summary>Another tenant's task, and a task that never existed, are the same 404; the other tenant's approver cannot touch it.</summary>
    [Fact]
    public async Task Resolve_CrossTenantAndMissing_AreTheSame404()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());
        var foreign = Client(UserToken(_foreignApproverId, _otherTenantId));

        using var crossTenant = await Resolve(foreign, taskId, "Approved");
        using var missing = await Resolve(foreign, Guid.NewGuid(), "Approved");
        using var crossTenantRead = await foreign.GetAsync($"/api/v1/approval-tasks/{taskId}");

        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crossTenantRead.StatusCode);
        Assert.Equal("Pending", (await ReadAsync(taskId)).Status);
    }

    /// <summary>Two approvers resolving the same task at the same instant through the API: exactly one 204 and one 409, repeatedly.</summary>
    [Fact]
    public async Task Resolve_TwoSessionsAtOnce_OneSucceedsOneConflicts()
    {
        for (var trial = 0; trial < 5; trial++)
        {
            var taskId = await CreateTaskAsync(await NewRunAsync());
            var a = Client(UserToken(_approverId));
            var b = Client(UserToken(_otherApproverId));
            using var gate = new ManualResetEventSlim(false);

            var first = Task.Run(async () => { gate.Wait(); return await Resolve(a, taskId, "Approved"); });
            var second = Task.Run(async () => { gate.Wait(); return await Resolve(b, taskId, "Rejected"); });
            gate.Set();
            var results = await Task.WhenAll(first, second);

            var codes = results.Select(r => r.StatusCode).OrderBy(c => (int)c).ToArray();
            Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict }, codes);
            foreach (var r in results)
            {
                r.Dispose();
            }
        }
    }

    /// <summary>An unknown decision word is a 400, not a resolution.</summary>
    [Fact]
    public async Task Resolve_UnknownDecision_Is400()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        using var response = await Resolve(Client(UserToken(_approverId)), taskId, "Maybe");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Pending", (await ReadAsync(taskId)).Status);
    }

    // --- inbox queries -----------------------------------------------------------------------------

    /// <summary>Pending lists only tasks the caller may resolve; the closed list shows what they or their role closed.</summary>
    [Fact]
    public async Task PendingAndClosed_AreFilteredToTheCaller()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        var approverPending = await Client(UserToken(_approverId)).GetFromJsonAsync<List<Created2>>("/api/v1/approval-tasks/pending");
        var viewerPending = await Client(UserToken(_viewerId)).GetFromJsonAsync<List<Created2>>("/api/v1/approval-tasks/pending");
        var foreignPending = await Client(UserToken(_foreignApproverId, _otherTenantId)).GetFromJsonAsync<List<Created2>>("/api/v1/approval-tasks/pending");

        Assert.Contains(approverPending!, t => t.ApprovalTaskId == taskId);
        Assert.DoesNotContain(viewerPending!, t => t.ApprovalTaskId == taskId);
        Assert.DoesNotContain(foreignPending!, t => t.ApprovalTaskId == taskId);

        using (await Resolve(Client(UserToken(_approverId)), taskId, "Approved"))
        {
        }

        var closed = await Client(UserToken(_approverId)).GetFromJsonAsync<List<Created2>>("/api/v1/approval-tasks/closed");
        var pendingAfter = await Client(UserToken(_approverId)).GetFromJsonAsync<List<Created2>>("/api/v1/approval-tasks/pending");
        Assert.Contains(closed!, t => t.ApprovalTaskId == taskId);
        Assert.DoesNotContain(pendingAfter!, t => t.ApprovalTaskId == taskId);
    }

    private sealed record Created2(Guid ApprovalTaskId);

    // --- cancel for run ----------------------------------------------------------------------------

    /// <summary>Closing a cancelled run's tasks marks only that run's Pending tasks Cancelled; a resolved one is untouched and a later resolve is a 409.</summary>
    [Fact]
    public async Task CancelForRun_ClosesOnlyThatRunsPendingTasks()
    {
        var runId = await NewRunAsync();
        var otherRun = await NewRunAsync();
        var pending = await CreateTaskAsync(runId);
        var alreadyResolved = await CreateTaskAsync(runId, "OtherGate"); // a different node: the same node would be the same pending task (idempotent create)
        var otherRunsTask = await CreateTaskAsync(otherRun);
        using (await Resolve(Client(UserToken(_approverId)), alreadyResolved, "Approved"))
        {
        }

        using var response = await Client(ServiceToken()).PostAsJsonAsync("/internal/v1/approval-tasks/cancel-for-run", new { runId });
        var body = await response.Content.ReadFromJsonAsync<CloseResult>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, body!.Closed);
        Assert.Equal("Cancelled", (await ReadAsync(pending)).Status);
        Assert.Equal("Resolved", (await ReadAsync(alreadyResolved)).Status);
        Assert.Equal("Pending", (await ReadAsync(otherRunsTask)).Status);

        using var late = await Resolve(Client(UserToken(_approverId)), pending, "Approved");
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    private sealed record CloseResult(int Closed);

    /// <summary>A service token minted for another tenant cannot close this tenant's run's tasks (a 404, like a missing run).</summary>
    [Fact]
    public async Task CancelForRun_FromAnotherTenantsServiceToken_Is404_ClosesNothing()
    {
        var runId = await NewRunAsync();
        var taskId = await CreateTaskAsync(runId);

        using var response = await Client(ServiceToken(_otherTenantId)).PostAsJsonAsync("/internal/v1/approval-tasks/cancel-for-run", new { runId });

        // The acting tenant is confirmed against the run: another tenant's run is the same 404 as a run that does not exist.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var missing = await Client(ServiceToken(_otherTenantId)).PostAsJsonAsync("/internal/v1/approval-tasks/cancel-for-run", new { runId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("Pending", (await ReadAsync(taskId)).Status);
    }

    /// <summary>A service token for another tenant cannot create a task on this tenant's run: the same 404 as a missing run, and nothing is created.</summary>
    [Fact]
    public async Task Create_ForAnotherTenantsRun_IsTheSame404AsAMissingRun_AndCreatesNothing()
    {
        var runId = await NewRunAsync();
        var body = new { runId, nodeId = "ForeignGate", assigneeRule = "role:Approver", slaWindowMinutes = 60 };

        using var foreign = await Client(ServiceToken(_otherTenantId)).PostAsJsonAsync("/internal/v1/approval-tasks", body);
        using var missing = await Client(ServiceToken(_tenantId)).PostAsJsonAsync("/internal/v1/approval-tasks", new { runId = Guid.NewGuid(), nodeId = "ForeignGate", assigneeRule = "role:Approver", slaWindowMinutes = 60 });

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM hitl.ApprovalTasks WHERE RunId = @R AND NodeId = 'ForeignGate'";
        count.Parameters.AddWithValue("@R", runId);
        Assert.Equal(0, (int)(await count.ExecuteScalarAsync())!);
    }

    // --- GET /api/v1/approval-tasks/{id} visibility (security N1) ----------------------------------

    /// <summary>A member of the task's assignee role may read it.</summary>
    [Fact]
    public async Task GetById_ByAssigneeRoleMember_Is200()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        using var response = await Client(UserToken(_otherApproverId)).GetAsync($"/api/v1/approval-tasks/{taskId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A holder of the override role (Admin) may read it although the rule names Approver.</summary>
    [Fact]
    public async Task GetById_ByOverrideRoleHolder_Is200()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());

        using var response = await Client(UserToken(_adminId)).GetAsync($"/api/v1/approval-tasks/{taskId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A Viewer in the same tenant is refused with the SAME 404 (same body) as for a task that does not exist.</summary>
    [Fact]
    public async Task GetById_ByViewer_IsTheSame404_AsAMissingTask()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());
        var viewer = Client(UserToken(_viewerId));

        using var existing = await viewer.GetAsync($"/api/v1/approval-tasks/{taskId}");
        using var missing = await viewer.GetAsync($"/api/v1/approval-tasks/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, existing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await existing.Content.ReadAsStringAsync());
    }

    /// <summary>The viewer is refused after the task closes too, and an assignee still sees the closed task.</summary>
    [Fact]
    public async Task GetById_AfterTheTaskCloses_StillFollowsTheSameRule()
    {
        var taskId = await CreateTaskAsync(await NewRunAsync());
        using var resolved = await Resolve(Client(UserToken(_approverId)), taskId, "Approved");
        Assert.Equal(HttpStatusCode.NoContent, resolved.StatusCode);

        using var asViewer = await Client(UserToken(_viewerId)).GetAsync($"/api/v1/approval-tasks/{taskId}");
        using var asApprover = await Client(UserToken(_otherApproverId)).GetAsync($"/api/v1/approval-tasks/{taskId}");

        Assert.Equal(HttpStatusCode.NotFound, asViewer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asApprover.StatusCode);
    }

    // --- the real DTF publisher --------------------------------------------------------------------

    /// <summary>The real publisher raises a real DTF external event for a real instance, and quietly does nothing when there is none.</summary>
    [Fact]
    public async Task DurableTaskApprovalEventPublisher_RaisesARealEvent_ForARealInstance()
    {
        var service = new SqlOrchestrationService(new SqlOrchestrationServiceSettings(TestSupport.ConnectionString, DtfSchema, DtfSchema));
        var client = new TaskHubClient(service);
        var instanceId = Guid.NewGuid();
        await client.CreateOrchestrationInstanceAsync("NotRegistered", "1", instanceId.ToString(), null);
        var publisher = new DurableTaskApprovalEventPublisher(client, NullLogger<DurableTaskApprovalEventPublisher>.Instance);

        await publisher.PublishApprovalResolvedAsync(new RunId(instanceId), new ApprovalTaskId(Guid.NewGuid()), ApprovalDecision.Approved, CancellationToken.None);
        await publisher.PublishApprovalResolvedAsync(new RunId(Guid.NewGuid()), new ApprovalTaskId(Guid.NewGuid()), ApprovalDecision.Rejected, CancellationToken.None);

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {DtfSchema}.NewEvents WHERE InstanceID = @Id AND Name = 'ApprovalResolved';";
        command.Parameters.AddWithValue("@Id", instanceId.ToString());
        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
    }
}
