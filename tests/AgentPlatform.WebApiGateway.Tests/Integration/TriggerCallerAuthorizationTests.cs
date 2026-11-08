// File: TriggerCallerAuthorizationTests.cs
// A trigger-fired run presents the trigger id as its token subject and holds no persona. The Gateway
// admits that caller for run start ONLY (interim until build-identity-provider adds allow-listed
// service clients), and only for the workflow its own enabled trigger belongs to. These tests run
// against the real host, the real EfTriggerCallerVerifier and real registry rows: an enabled trigger
// is admitted on its own workflow; it is refused on rerun, on another workflow of the same tenant and
// on a soft-deleted workflow; a disabled trigger, one from another tenant and an unknown subject are
// refused; and an enabled trigger gets nothing beyond run start (reading or cancelling runs is refused).

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Interim trigger-caller admission for run start - see this file's own header.</summary>
public sealed class TriggerCallerAuthorizationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public TriggerCallerAuthorizationTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Inserts a workflow (optionally soft-deleted) and one trigger for it in <paramref name="tenantId"/>, returning both ids.</summary>
    private static async Task<(Guid TriggerId, Guid WorkflowId)> CreateTriggerAsync(Guid tenantId, Guid createdBy, bool enabled, bool deleted = false)
    {
        var workflowId = Guid.NewGuid();
        var triggerId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, DeletedAt) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), CASE WHEN @D = 1 THEN SYSUTCDATETIME() END);
            INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Cron', '{}', @E);";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", $"trigger-caller-{workflowId:N}");
        command.Parameters.AddWithValue("@U", createdBy);
        command.Parameters.AddWithValue("@Trg", triggerId);
        command.Parameters.AddWithValue("@E", enabled);
        command.Parameters.AddWithValue("@D", deleted);
        await command.ExecuteNonQueryAsync();
        return (triggerId, workflowId);
    }

    /// <summary>Sends a request with an identity-only token whose subject is <paramref name="subject"/>; a POST to /runs asks for <paramref name="workflowId"/> (or a random one).</summary>
    private async Task<HttpStatusCode> SendAsync(Guid subject, Guid tenantId, HttpMethod method, string path, Guid? workflowId = null)
    {
        using var client = _factory.CreateClient();
        var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(subject, tenantId));
        tokenResponse.EnsureSuccessStatusCode();
        var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (method == HttpMethod.Post)
        {
            request.Content = JsonContent.Create(new StartRunHttpRequest((workflowId ?? Guid.NewGuid()).ToString(), "{}"));
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>An enabled trigger is admitted for run start of its own workflow, and for nothing else.</summary>
    [Fact]
    public async Task EnabledTrigger_IsAdmittedForRunStartOfItsOwnWorkflowOnly()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (trigger, workflow) = await CreateTriggerAsync(tenantId, userId, enabled: true);

        var start = await SendAsync(trigger, tenantId, HttpMethod.Post, "/api/v1/runs", workflow);
        Assert.NotEqual(HttpStatusCode.Forbidden, start);
        Assert.NotEqual(HttpStatusCode.Unauthorized, start);
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Get, "/api/v1/runs"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, $"/api/v1/runs/{Guid.NewGuid()}/cancel"));
    }

    /// <summary>The trigger fallback never applies to rerun.</summary>
    [Fact]
    public async Task EnabledTrigger_IsRefusedOnRerun()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (trigger, _) = await CreateTriggerAsync(tenantId, userId, enabled: true);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, $"/api/v1/runs/{Guid.NewGuid()}/rerun"));
    }

    /// <summary>A trigger caller asking to start another workflow of its own tenant, or a soft-deleted one, is refused.</summary>
    [Fact]
    public async Task EnabledTrigger_IsRefusedOnAnotherWorkflow_AndOnASoftDeletedOne()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (trigger, _) = await CreateTriggerAsync(tenantId, userId, enabled: true);
        var (_, otherWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true);
        var (deletedTrigger, deletedWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true, deleted: true);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, "/api/v1/runs", otherWorkflow));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(deletedTrigger, tenantId, HttpMethod.Post, "/api/v1/runs", deletedWorkflow));
    }

    /// <summary>A disabled trigger, a trigger of another tenant, and an unknown subject are all refused, even on their own workflow.</summary>
    [Fact]
    public async Task DisabledTrigger_OtherTenantsTrigger_AndUnknownSubject_AreRefused()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (otherTenantId, otherUserId) = await TestSupport.CreateTestTenantAsync();
        var (disabled, disabledWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: false);
        var (otherTenants, otherTenantsWorkflow) = await CreateTriggerAsync(otherTenantId, otherUserId, enabled: true);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(disabled, tenantId, HttpMethod.Post, "/api/v1/runs", disabledWorkflow));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(otherTenants, tenantId, HttpMethod.Post, "/api/v1/runs", otherTenantsWorkflow));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(Guid.NewGuid(), tenantId, HttpMethod.Post, "/api/v1/runs"));
    }

    /// <summary>The real verifier: own workflow, any workflow (null), wrong workflow, soft-deleted, disabled and other-tenant cases.</summary>
    [Fact]
    public async Task EfTriggerCallerVerifier_ChecksTenantEnabledWorkflowAndSoftDelete()
    {
        var verifier = new EfTriggerCallerVerifier(TestSupport.ConnectionString);
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (otherTenantId, otherUserId) = await TestSupport.CreateTestTenantAsync();
        var (trigger, workflow) = await CreateTriggerAsync(tenantId, userId, enabled: true);
        var (_, otherWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true);
        var (deletedTrigger, deletedWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true, deleted: true);
        var (disabled, disabledWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: false);
        var (foreign, foreignWorkflow) = await CreateTriggerAsync(otherTenantId, otherUserId, enabled: true);

        Assert.True(await verifier.IsEnabledTriggerAsync(tenantId, trigger, workflow, CancellationToken.None));
        Assert.True(await verifier.IsEnabledTriggerAsync(tenantId, trigger, null, CancellationToken.None));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, trigger, otherWorkflow, CancellationToken.None));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, deletedTrigger, deletedWorkflow, CancellationToken.None));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, deletedTrigger, null, CancellationToken.None));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, disabled, disabledWorkflow, CancellationToken.None));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, foreign, foreignWorkflow, CancellationToken.None));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, Guid.NewGuid(), null, CancellationToken.None));
    }
}
