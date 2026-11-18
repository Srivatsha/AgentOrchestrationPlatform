// File: InProcessApprovalsHttpTests.cs
// The Gateway-to-Approvals hop is now IN PROCESS (build-platform-api-consolidation). This is the end-to-end proof through the
// real Platform API host: the Gateway's approval inbox and resolve routes run on the REAL in-process adapter over the REAL
// Approvals services and stores (no scripted fake of the approvals port, no Approvals HTTP server, no base address), with a
// real task row in hitl.ApprovalTasks. The acting user is the validated token's subject; the assignee rule, the persona
// permission and the atomic resolve behave exactly as they did over HTTP.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>Gateway approval routes over the real in-process Approvals adapter.</summary>
public sealed class InProcessApprovalsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private PersonaTenant _tenant = null!;
    private Guid _taskId;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public InProcessApprovalsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a persona tenant and one pending task assigned to the Approver role, on a real run.</summary>
    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid();
        _taskId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@W, @T, @N, 'in-process approvals test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
            INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
            VALUES (@K, @R, 'gate', 'Pending', 'role:Approver', DATEADD(hour, 1, SYSUTCDATETIME()), SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@W", w);
        command.Parameters.AddWithValue("@T", _tenant.TenantId);
        command.Parameters.AddWithValue("@N", $"inproc-appr-{w:N}");
        command.Parameters.AddWithValue("@U", _tenant.Users["Admin"]);
        command.Parameters.AddWithValue("@V", v);
        command.Parameters.AddWithValue("@R", r);
        command.Parameters.AddWithValue("@Rs", r.ToString());
        command.Parameters.AddWithValue("@K", _taskId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>An Approver sees the task in the inbox (listed through the in-process Approvals query); a Viewer is refused by the persona policy.</summary>
    [Fact]
    public async Task Inbox_ListsTheTaskForAnApprover_AndRefusesAViewer()
    {
        using var approver = await _tenant.ClientAsync(_factory, "Approver");
        using var viewer = await _tenant.ClientAsync(_factory, "Viewer");

        using var listed = await approver.GetAsync("/api/v1/approvals");
        using var refused = await viewer.GetAsync("/api/v1/approvals");

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var rows = (await listed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
        Assert.Contains(rows.EnumerateArray(), row => row.GetProperty("taskId").GetString() == _taskId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    /// <summary>Resolving through the Gateway records the TOKEN's user as the resolver, closes the task, and a repeat is a 409.</summary>
    [Fact]
    public async Task Resolve_RunsThroughTheInProcessAdapter_AsTheTokensUser()
    {
        using var approver = await _tenant.ClientAsync(_factory, "Approver");

        using var first = await approver.PostAsJsonAsync($"/api/v1/approvals/{_taskId}/resolve", new { decision = "approved", comment = "ok" });
        approver.DefaultRequestHeaders.Remove("Idempotency-Key");
        approver.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var second = await approver.PostAsJsonAsync($"/api/v1/approvals/{_taskId}/resolve", new { decision = "approved", comment = "again" });

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var resolvedBy = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM hitl.ApprovalTasks WHERE ApprovalTaskId = @K AND Status = 'Resolved' AND ResolvedBy = @U",
            ("@K", _taskId), ("@U", _tenant.Users["Approver"]));
        Assert.Equal(1, resolvedBy);
    }

    /// <summary>A user without the persona permission (an Author) is refused before the Approvals service is called, and the task stays pending.</summary>
    [Fact]
    public async Task Resolve_ByAPersonaWithoutApprovalsResolve_IsRefused_AndNothingChanges()
    {
        using var author = await _tenant.ClientAsync(_factory, "Author");

        using var response = await author.PostAsJsonAsync($"/api/v1/approvals/{_taskId}/resolve", new { decision = "approved", comment = "no" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM hitl.ApprovalTasks WHERE ApprovalTaskId = @K AND Status = 'Pending'", ("@K", _taskId)));
    }
}
