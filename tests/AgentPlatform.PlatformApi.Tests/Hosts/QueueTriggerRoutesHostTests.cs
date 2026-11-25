// File: QueueTriggerRoutesHostTests.cs
// The trigger administration ROUTES of the queue consumer (build-queue-consumer) over HTTP on the real Platform API host: real JWT validation, real tenant resolution, real
// persona permissions and project access, the real trigger admin service and the real audit writer (rows are read back from audit.AuditEvents):
//   - POST a Queue trigger (201, queueId and maxConcurrency echoed) and its Granted audit row; a queue of another project and a random queue id are the SAME 404 (same title) with
//     Denied audit rows; a limit above the tenant ceiling is 400 with a Denied row;
//   - PUT changes the limit, PUT enabled disables, DELETE answers 204 and the trigger leaves the list; deleting again is 404; each is audited;
//   - a Viewer persona is refused (403) on create, change and delete, and nothing changes;
//   - threat note QC20: when the required Granted audit write FAILS, the create, change, enable/disable and delete routes answer 500 and the change does NOT stand (the change and its
//     Granted row share one transaction), and a worker cycle claims nothing for a trigger that was never applied.
// Everything is created per test and removed at the end.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueueConsumer.Application;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Queue trigger routes over HTTP.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class QueueTriggerRoutesHostTests : IClassFixture<QueueTriggerRoutesHostTests.HostFixture>, IAsyncLifetime
{
    /// <summary>One host without background services.</summary>
    public sealed class HostFixture : IDisposable
    {
        /// <summary>Creates the fixture.</summary>
        public HostFixture() => Host = new PlatformHostFactory(backgroundServices: false);

        /// <summary>Gets the host.</summary>
        public PlatformHostFactory Host { get; }

        /// <inheritdoc />
        public void Dispose() => Host.Dispose();
    }

    private readonly PlatformHostFactory _host;
    private readonly TriggerSeed _seed = new();
    private readonly List<Guid> _tenants = new();
    private Guid _tenantId;
    private Guid _adminId;
    private Guid _viewerId;
    private Guid _projectId;
    private Guid _workflowId;
    private Guid _queueId;
    private Guid _otherProjectQueueId;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host.</param>
    public QueueTriggerRoutesHostTests(HostFixture fixture) => _host = fixture.Host;

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> CountAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        var (tenantId, adminId) = await _seed.CreateTenantAsync();
        _tenants.Add(tenantId);
        _tenantId = tenantId;
        _adminId = adminId;
        _viewerId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@V, @E, @S, 'Queue routes viewer');
            INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T, @V);
            INSERT INTO tenancy.TenantUsers (TenantId, UserId) SELECT @T, @A WHERE NOT EXISTS (SELECT 1 FROM tenancy.TenantUsers WHERE TenantId = @T AND UserId = @A);
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @T, @A, RoleId FROM tenancy.Roles WHERE Name = 'Admin';
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @T, @V, RoleId FROM tenancy.Roles WHERE Name = 'Viewer';",
            ("@T", tenantId), ("@A", adminId), ("@V", _viewerId), ("@E", $"{_viewerId:N}@queue.routes.local"), ("@S", $"qr-{_viewerId:N}"));
        _projectId = await _seed.CreateProjectAsync(tenantId, adminId, $"QR project {Guid.NewGuid():N}");
        var other = await _seed.CreateProjectAsync(tenantId, adminId, $"QR other {Guid.NewGuid():N}");
        (_workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, adminId, projectId: _projectId);
        _queueId = Guid.NewGuid();
        _otherProjectQueueId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);
            INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q2, @T, @P2, @N2);",
            ("@Q", _queueId), ("@T", tenantId), ("@P", _projectId), ("@N", $"QR queue {_queueId:N}"), ("@Q2", _otherProjectQueueId), ("@P2", other), ("@N2", $"QR other queue {_otherProjectQueueId:N}"));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var tenant in _tenants)
        {
            try
            {
                await ExecAsync(@"
                    UPDATE registry.Triggers SET IsEnabled = 0 WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
                    DELETE FROM queues.WorkQueues WHERE TenantId = @T;", ("@T", tenant));
            }
            catch (SqlException)
            {
            }
        }

        await _seed.CleanupAsync();
    }

    private HttpClient ClientFor(Guid userId, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? factory = null)
    {
        factory ??= _host;
        var config = factory.Services.GetRequiredService<IConfiguration>();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:SigningKeyBase64"]!));
        var token = new JwtSecurityToken(
            issuer: config["Jwt:Issuer"] ?? "https://webapi-gateway.local.agentplatform",
            audience: config["Jwt:Audience"] ?? "agentplatform-console",
            claims: new[] { new Claim("sub", userId.ToString()), new Claim("tenant_id", _tenantId.ToString()) },
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private string Triggers => $"/api/v1/workflows/{_workflowId}/triggers";

    private Task<int> AuditAsync(string eventType, string outcome, string? reason = null) => CountAsync(
        "SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = @E AND Outcome = @O AND (@R IS NULL OR ReasonCode = @R);",
        ("@T", _tenantId), ("@E", eventType), ("@O", outcome), ("@R", reason));

    private static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;

    /// <summary>Create, change, disable and delete a Queue trigger over HTTP; every step is audited and the trigger leaves the list when deleted.</summary>
    [Fact]
    public async Task QueueTrigger_CreateChangeDisableDelete_OverHttp_AreAudited()
    {
        using var admin = ClientFor(_adminId);

        using var created = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId, maxConcurrency = 2 }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var trigger = body.RootElement.GetProperty("trigger");
        var triggerId = trigger.GetProperty("triggerId").GetGuid();
        Assert.Equal("Queue", trigger.GetProperty("triggerType").GetString());
        Assert.Equal(_queueId, trigger.GetProperty("queueId").GetGuid());
        Assert.Equal(2, trigger.GetProperty("maxConcurrency").GetInt32());
        Assert.Equal(1, await AuditAsync("triggers.trigger.created", "Granted"));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = 'triggers.trigger.created' AND Attributes LIKE '%' + @Q + '%';", ("@T", _tenantId), ("@Q", _queueId.ToString())));

        using var changed = await admin.PutAsync($"{Triggers}/{triggerId}", Json(new { maxConcurrency = 1 }));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(1, JsonDocument.Parse(await changed.Content.ReadAsStringAsync()).RootElement.GetProperty("maxConcurrency").GetInt32());
        Assert.Equal(1, await AuditAsync("triggers.trigger.updated", "Granted"));

        using var disabled = await admin.PutAsync($"{Triggers}/{triggerId}/enabled", Json(new { enabled = false }));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal(1, await AuditAsync("triggers.trigger.disabled", "Granted"));

        using var deleted = await admin.DeleteAsync($"{Triggers}/{triggerId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(1, await AuditAsync("triggers.trigger.deleted", "Granted"));
        using var list = await admin.GetAsync(Triggers);
        Assert.Equal(0, JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement.GetArrayLength());

        using var again = await admin.DeleteAsync($"{Triggers}/{triggerId}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(1, await AuditAsync("triggers.trigger.deleted", "Denied", "TRIGGER_NOT_FOUND"));
    }

    /// <summary>A queue of another project and a random queue id are the same 404 with the same text, both audited as refusals; a limit above the ceiling is 400.</summary>
    [Fact]
    public async Task QueueTrigger_CrossProjectQueueIsTheSame404AsAMissingQueue_AndTheLimitIsCapped()
    {
        using var admin = ClientFor(_adminId);

        using var crossProject = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _otherProjectQueueId }));
        using var missing = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.NotFound, crossProject.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await TitleAsync(missing), await TitleAsync(crossProject));
        Assert.Equal(2, await AuditAsync("triggers.trigger.created", "Denied", "QUEUE_NOT_FOUND"));

        using var tooMany = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId, maxConcurrency = 99 }));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(1, await AuditAsync("triggers.trigger.created", "Denied", "LIMIT_ABOVE_CEILING"));

        using var noQueue = await admin.PostAsync(Triggers, Json(new { type = "Queue" }));
        Assert.Equal(HttpStatusCode.BadRequest, noQueue.StatusCode);
        using var list = await admin.GetAsync(Triggers);
        Assert.Equal(0, JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement.GetArrayLength());
    }

    /// <summary>A Viewer is refused on create, change and delete (403) and nothing changes.</summary>
    [Fact]
    public async Task Viewer_IsRefusedOnCreateChangeAndDelete()
    {
        using var admin = ClientFor(_adminId);
        using var created = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId }));
        var triggerId = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("trigger").GetProperty("triggerId").GetGuid();

        using var viewer = ClientFor(_viewerId);
        using var create = await viewer.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId }));
        using var change = await viewer.PutAsync($"{Triggers}/{triggerId}", Json(new { maxConcurrency = 2 }));
        using var delete = await viewer.DeleteAsync($"{Triggers}/{triggerId}");

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        using var list = await admin.GetAsync(Triggers);
        Assert.Equal(1, JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement.GetArrayLength());
    }

    /// <summary>An audit writer that throws for every Granted trigger event while <see cref="Fail"/> is set; everything else goes to the real writer.</summary>
    private sealed class FailingGrantedTriggerAuditWriter : IAuditWriter
    {
        private readonly IAuditWriter _inner;

        /// <summary>Creates the decorator.</summary>
        /// <param name="inner">The real writer.</param>
        public FailingGrantedTriggerAuditWriter(IAuditWriter inner) => _inner = inner;

        /// <summary>Gets or sets whether Granted trigger events fail.</summary>
        public static volatile bool Fail;

        /// <summary>Gets or sets whether the failure is the production writer's <see cref="AuditWriteException"/> (answered 503 by the capture filter) rather than an unhandled exception (500).</summary>
        public static volatile bool AsAuditWriteException;

        /// <inheritdoc />
        public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            if (Fail && auditEvent.Outcome == AuditOutcome.Granted && auditEvent.EventType.StartsWith("triggers.trigger.", StringComparison.Ordinal))
            {
                throw AsAuditWriteException
                    ? new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit event could not be written.", new InvalidOperationException("The audit store is unavailable (test)."))
                    : new InvalidOperationException("The audit store is unavailable (test).");
            }

            return _inner.AppendAsync(auditEvent, cancellationToken);
        }
    }

    /// <summary>The host with the real audit writer wrapped by <see cref="FailingGrantedTriggerAuditWriter"/>.</summary>
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> FailingAuditHost() => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
    {
        var real = services.Single(d => d.ServiceType == typeof(IAuditWriter));
        services.Remove(real);
        services.AddSingleton<AuditWriter>();
        services.AddSingleton<IAuditWriter>(sp => new FailingGrantedTriggerAuditWriter(sp.GetRequiredService<AuditWriter>()));
    }));

    /// <summary>Sends a request; an unhandled exception in the host (which a real server answers with 500) is reported as 500.</summary>
    private static async Task<HttpStatusCode> StatusOfAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            using var response = await send();
            return response.StatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HttpStatusCode.InternalServerError;
        }
    }

    private async Task<(bool Enabled, DateTime? DeletedAt, string Config)> TriggerRowAsync(Guid triggerId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT IsEnabled, DeletedAt, ConfigJson FROM registry.Triggers WHERE TriggerId = @T;";
        command.Parameters.AddWithValue("@T", triggerId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetBoolean(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1), reader.GetString(2));
    }

    private async Task<Guid> AddQueueItemAsync()
    {
        var itemId = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt) VALUES (@I, @Q, 1, 0, '{}', 0, SYSUTCDATETIME());",
            ("@I", itemId), ("@Q", _queueId));
        return itemId;
    }

    private async Task<int> ItemStatusAsync(Guid itemId) => await CountAsync("SELECT CAST(StatusId AS INT) FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemId));

    private static async Task CycleAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(CancellationToken.None);
    }

    /// <summary>
    /// QC20 with the PRODUCTION failure type: the real audit writer throws AuditWriteException, which the capture filter answers 503 (not 500). Create, change, enable/disable and delete each
    /// answer 503 and leave the trigger exactly as it was (the change and its Granted row share one transaction, so the rollback is proven by the unchanged row and the absent Granted rows).
    /// </summary>
    [Fact]
    public async Task AllRoutes_WhenTheGrantedAuditWriteThrowsAuditWriteException_Answer503_AndRollBack()
    {
        using var failing = FailingAuditHost();
        using var admin = ClientFor(_adminId, failing);
        using var created = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId, maxConcurrency = 2 }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var triggerId = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("trigger").GetProperty("triggerId").GetGuid();
        var before = await TriggerRowAsync(triggerId);

        FailingGrantedTriggerAuditWriter.AsAuditWriteException = true;
        FailingGrantedTriggerAuditWriter.Fail = true;
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOfAsync(() => admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId }))));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOfAsync(() => admin.PutAsync($"{Triggers}/{triggerId}", Json(new { maxConcurrency = 1 }))));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOfAsync(() => admin.PutAsync($"{Triggers}/{triggerId}/enabled", Json(new { enabled = false }))));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOfAsync(() => admin.DeleteAsync($"{Triggers}/{triggerId}")));
        }
        finally
        {
            FailingGrantedTriggerAuditWriter.Fail = false;
            FailingGrantedTriggerAuditWriter.AsAuditWriteException = false;
        }

        Assert.Equal(before, await TriggerRowAsync(triggerId));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM registry.Triggers WHERE WorkflowId = @W;", ("@W", _workflowId)));
        Assert.Equal(1, await AuditAsync("triggers.trigger.created", "Granted"));
        Assert.Equal(0, await AuditAsync("triggers.trigger.updated", "Granted"));
        Assert.Equal(0, await AuditAsync("triggers.trigger.disabled", "Granted"));
        Assert.Equal(0, await AuditAsync("triggers.trigger.deleted", "Granted"));
    }

    /// <summary>QC20: a failed Granted audit write on CREATE answers 500, leaves no trigger behind, and a worker cycle claims nothing.</summary>
    [Fact]
    public async Task Create_WhenTheGrantedAuditWriteFails_DoesNotStand_AndTheWorkerClaimsNothing()
    {
        using var failing = FailingAuditHost();
        using var admin = ClientFor(_adminId, failing);
        var itemId = await AddQueueItemAsync();
        FailingGrantedTriggerAuditWriter.Fail = true;
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId }))));
            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.PostAsync(Triggers, Json(new { type = "Cron", cronExpression = "0 3 * * *" }))));
            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.PostAsync(Triggers, Json(new { type = "Webhook" }))));
        }
        finally
        {
            FailingGrantedTriggerAuditWriter.Fail = false;
        }

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM registry.Triggers WHERE WorkflowId = @W;", ("@W", _workflowId)));
        await CycleAsync(failing);
        Assert.Equal(1, await ItemStatusAsync(itemId));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM queues.QueueItemRuns WHERE ItemId = @I;", ("@I", itemId)));
        Assert.Equal(0, await AuditAsync("triggers.trigger.created", "Granted"));
    }

    /// <summary>QC20: a failed Granted audit write on CHANGE, DISABLE and DELETE answers 500 and leaves the trigger exactly as it was; on ENABLE it stays disabled and the worker claims nothing.</summary>
    [Fact]
    public async Task ChangeEnableDisableDelete_WhenTheGrantedAuditWriteFails_DoNotStand()
    {
        using var failing = FailingAuditHost();
        using var admin = ClientFor(_adminId, failing);
        using var created = await admin.PostAsync(Triggers, Json(new { type = "Queue", queueId = _queueId, maxConcurrency = 2 }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var triggerId = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("trigger").GetProperty("triggerId").GetGuid();
        var before = await TriggerRowAsync(triggerId);
        Assert.True(before.Enabled);

        FailingGrantedTriggerAuditWriter.Fail = true;
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.PutAsync($"{Triggers}/{triggerId}", Json(new { maxConcurrency = 1 }))));
            Assert.Equal(before, await TriggerRowAsync(triggerId));

            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.PutAsync($"{Triggers}/{triggerId}/enabled", Json(new { enabled = false }))));
            Assert.Equal(before, await TriggerRowAsync(triggerId));

            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.DeleteAsync($"{Triggers}/{triggerId}")));
            Assert.Equal(before, await TriggerRowAsync(triggerId));
        }
        finally
        {
            FailingGrantedTriggerAuditWriter.Fail = false;
        }

        // Disable it for real, then fail to enable: it stays disabled, so a waiting item is not claimed.
        using var disabled = await admin.PutAsync($"{Triggers}/{triggerId}/enabled", Json(new { enabled = false }));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var disabledRow = await TriggerRowAsync(triggerId);
        Assert.False(disabledRow.Enabled);
        var itemId = await AddQueueItemAsync();
        FailingGrantedTriggerAuditWriter.Fail = true;
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, await StatusOfAsync(() => admin.PutAsync($"{Triggers}/{triggerId}/enabled", Json(new { enabled = true }))));
        }
        finally
        {
            FailingGrantedTriggerAuditWriter.Fail = false;
        }

        Assert.Equal(disabledRow, await TriggerRowAsync(triggerId));
        await CycleAsync(failing);
        Assert.Equal(1, await ItemStatusAsync(itemId));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM queues.QueueItemRuns WHERE ItemId = @I;", ("@I", itemId)));
        Assert.Equal(0, await AuditAsync("triggers.trigger.updated", "Granted"));
        Assert.Equal(0, await AuditAsync("triggers.trigger.enabled", "Granted"));
        Assert.Equal(0, await AuditAsync("triggers.trigger.deleted", "Granted"));
        Assert.Equal(1, await AuditAsync("triggers.trigger.disabled", "Granted"));
    }
}
