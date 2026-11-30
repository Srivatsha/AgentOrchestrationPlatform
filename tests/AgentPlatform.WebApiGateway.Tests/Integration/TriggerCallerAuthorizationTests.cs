// File: TriggerCallerAuthorizationTests.cs
// Trigger-fired runs no longer arrive over HTTP: the trigger scheduler starts them in process as the trigger-scheduler
// service account (see InProcessWorkflowRunTriggerTests). That also retired the interim path that admitted a user-style
// token whose subject was a trigger id. These tests run against the real host, the real EfTriggerCallerVerifier and real
// registry rows and prove (1) the retired path is really gone: a token naming an enabled trigger as its subject, holding
// no persona, is refused on run start, rerun, read and cancel; and (2) the verifier that now confines the in-process
// starter answers correctly for own workflow, any workflow, wrong workflow, soft-deleted, disabled and other-tenant cases.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The retired trigger-caller path stays retired, and the trigger verifier still answers correctly - see this file's own header.</summary>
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
    private static async Task<(Guid TriggerId, Guid WorkflowId)> CreateTriggerAsync(Guid tenantId, Guid createdBy, bool enabled, bool deleted = false, string type = "Cron")
    {
        var workflowId = Guid.NewGuid();
        var triggerId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, DeletedAt) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), CASE WHEN @D = 1 THEN SYSUTCDATETIME() END);
            INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, @Type, '{}', @E);";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", $"trigger-caller-{workflowId:N}");
        command.Parameters.AddWithValue("@U", createdBy);
        command.Parameters.AddWithValue("@Trg", triggerId);
        command.Parameters.AddWithValue("@E", enabled);
        command.Parameters.AddWithValue("@D", deleted);
        command.Parameters.AddWithValue("@Type", type);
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

    /// <summary>A token whose subject is an enabled trigger of the tenant (no persona) gets nothing: the old fallback is gone.</summary>
    [Fact]
    public async Task TokenNamingAnEnabledTriggerAsSubject_IsRefusedEverywhere_NoFallbackAnyMore()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (trigger, workflow) = await CreateTriggerAsync(tenantId, userId, enabled: true);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, "/api/v1/runs", workflow));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, $"/api/v1/runs/{Guid.NewGuid()}/rerun"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Get, "/api/v1/runs"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, $"/api/v1/runs/{Guid.NewGuid()}/cancel"));
    }

    /// <summary>The real verifier: own workflow, any workflow (null), wrong workflow, soft-deleted, disabled and other-tenant cases.</summary>
    [Fact]
    public async Task EfTriggerCallerVerifier_ChecksTenantEnabledWorkflowAndSoftDelete()
    {
        var verifier = new EfTriggerCallerVerifier(TestSupport.ConnectionString);
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (otherTenantId, otherUserId) = await TestSupport.CreateOtherTenantAsync();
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

    /// <summary>The verifier ties a trigger to the type the acting account may start: a Queue trigger only for "Queue", a Cron or Webhook trigger only for those, none for an empty list, any for null.</summary>
    [Fact]
    public async Task EfTriggerCallerVerifier_ChecksTheTriggerType()
    {
        var verifier = new EfTriggerCallerVerifier(TestSupport.ConnectionString);
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (queue, queueWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true, type: "Queue");
        var (cron, cronWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true, type: "Cron");
        var (webhook, webhookWorkflow) = await CreateTriggerAsync(tenantId, userId, enabled: true, type: "Webhook");
        var queueOnly = new[] { "Queue" };
        var schedulerTypes = new[] { "Cron", "Webhook" };

        Assert.True(await verifier.IsEnabledTriggerAsync(tenantId, queue, queueWorkflow, CancellationToken.None, queueOnly));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, cron, cronWorkflow, CancellationToken.None, queueOnly));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, webhook, webhookWorkflow, CancellationToken.None, queueOnly));
        Assert.True(await verifier.IsEnabledTriggerAsync(tenantId, cron, cronWorkflow, CancellationToken.None, schedulerTypes));
        Assert.True(await verifier.IsEnabledTriggerAsync(tenantId, webhook, webhookWorkflow, CancellationToken.None, schedulerTypes));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, queue, queueWorkflow, CancellationToken.None, schedulerTypes));
        Assert.False(await verifier.IsEnabledTriggerAsync(tenantId, queue, queueWorkflow, CancellationToken.None, Array.Empty<string>()));
        Assert.True(await verifier.IsEnabledTriggerAsync(tenantId, queue, queueWorkflow, CancellationToken.None, null));
    }
}
