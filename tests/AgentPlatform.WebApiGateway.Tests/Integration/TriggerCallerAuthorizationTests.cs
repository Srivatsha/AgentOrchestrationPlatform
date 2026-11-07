// File: TriggerCallerAuthorizationTests.cs
// A trigger-fired run presents the trigger id as its token subject and holds no persona. The Gateway
// admits that caller for run start ONLY (interim until build-identity-provider adds allow-listed
// service clients), and only when the database confirms the subject is an enabled trigger of a
// workflow in the token's tenant. These tests run against the real host and real registry rows:
// an enabled trigger is admitted, a disabled one, one from another tenant, and an unknown subject
// are refused, and an enabled trigger gets nothing beyond run start (reading runs is refused).

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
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

    /// <summary>Inserts a workflow and one trigger for it in <paramref name="tenantId"/>, returning the trigger id.</summary>
    private static async Task<Guid> CreateTriggerAsync(Guid tenantId, Guid createdBy, bool enabled)
    {
        var workflowId = Guid.NewGuid();
        var triggerId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt) VALUES (@W, @T, @N, @U, SYSUTCDATETIME());
            INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Cron', '{}', @E);";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", $"trigger-caller-{workflowId:N}");
        command.Parameters.AddWithValue("@U", createdBy);
        command.Parameters.AddWithValue("@Trg", triggerId);
        command.Parameters.AddWithValue("@E", enabled);
        await command.ExecuteNonQueryAsync();
        return triggerId;
    }

    /// <summary>Sends a request with an identity-only token whose subject is <paramref name="subject"/>.</summary>
    private async Task<HttpStatusCode> SendAsync(Guid subject, Guid tenantId, HttpMethod method, string path)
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
            request.Content = JsonContent.Create(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"));
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>An enabled trigger of the token's tenant is admitted for run start, and for nothing else.</summary>
    [Fact]
    public async Task EnabledTrigger_IsAdmittedForRunStartOnly()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var trigger = await CreateTriggerAsync(tenantId, userId, enabled: true);

        Assert.NotEqual(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, "/api/v1/runs"));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await SendAsync(trigger, tenantId, HttpMethod.Post, "/api/v1/runs"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Get, "/api/v1/runs"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(trigger, tenantId, HttpMethod.Post, $"/api/v1/runs/{Guid.NewGuid()}/cancel"));
    }

    /// <summary>A disabled trigger, a trigger of another tenant, and an unknown subject are all refused.</summary>
    [Fact]
    public async Task DisabledTrigger_OtherTenantsTrigger_AndUnknownSubject_AreRefused()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var (otherTenantId, otherUserId) = await TestSupport.CreateTestTenantAsync();
        var disabled = await CreateTriggerAsync(tenantId, userId, enabled: false);
        var otherTenants = await CreateTriggerAsync(otherTenantId, otherUserId, enabled: true);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(disabled, tenantId, HttpMethod.Post, "/api/v1/runs"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(otherTenants, tenantId, HttpMethod.Post, "/api/v1/runs"));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(Guid.NewGuid(), tenantId, HttpMethod.Post, "/api/v1/runs"));
    }
}
