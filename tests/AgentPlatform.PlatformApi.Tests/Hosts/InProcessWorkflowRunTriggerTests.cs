// File: InProcessWorkflowRunTriggerTests.cs
// Triggers still start runs - now IN PROCESS, as the trigger-scheduler service account - proven on the real Platform API host
// against the real database, real permission checks, real tenancy and the real run-start service (the dispatch goes to a private,
// unserved Durable Task schema, so started runs stay inert):
//   - a due schedule trigger fires through the scheduler and a run row appears for the trigger's workflow, carrying the trigger id,
//     no user, and the workflow's own tenant, with the audit log naming the trigger-scheduler account; the same occurrence never
//     starts a second run;
//   - the shared-secret webhook route starts a run through the same path (and a wrong secret starts nothing);
//   - with svc.runs.start-for-trigger removed from the account (restored in a finally block), or the account deactivated,
//     a due trigger starts NO run, the refusal is logged, and the run starts once the permission is back;
//   - a trigger cannot start another workflow, another tenant's workflow, a soft-deleted workflow, or run while disabled;
//   - a retry of the same occurrence is idempotent, and a failed start releases the occurrence for a later retry.
// These tests change the seeded service permission rows in the test database for the length of one test and always restore
// them; the class shares the non-parallel host collection so nothing else runs meanwhile.

using System.Net;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using EnvironmentName = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName;
using MultiTenancyTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;
using TriggerId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.TriggerId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>The trigger-to-run path of the Platform API.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class InProcessWorkflowRunTriggerTests : IClassFixture<InProcessWorkflowRunTriggerTests.HostFixture>, IAsyncLifetime
{
    /// <summary>One host without background services, shared by the tests of this class.</summary>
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

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host.</param>
    public InProcessWorkflowRunTriggerTests(HostFixture fixture) => _host = fixture.Host;

    /// <inheritdoc />
    public Task InitializeAsync() => TriggerSeed.RestoreAsync();

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await TriggerSeed.RestoreAsync();
        await TriggerSeed.SetAccountActiveAsync(true);
        await _seed.CleanupAsync();
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>Creates a cron trigger through the real admin service, inside the tenant's scope.</summary>
    private async Task<Guid> CreateCronTriggerAsync(Guid tenantId, Guid workflowId)
    {
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        var created = await runner.RunAsync(new MultiTenancyTenantId(tenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateCronAsync(new WorkflowId(workflowId), "* * * * *");
        });
        return created.Trigger.TriggerId;
    }

    /// <summary>Runs one real scheduler polling cycle at a fixed instant that makes every "* * * * *" trigger due.</summary>
    private async Task RunSchedulerCycleAsync()
    {
        var clock = new FixedClock(new DateTimeOffset(DateTime.UtcNow.Date.AddHours(3).AddMinutes(7).AddSeconds(2), TimeSpan.Zero));
        using var scope = _host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var scheduler = new TriggerSchedulerService(
            sp.GetServices<ITrigger>(),
            sp.GetRequiredService<ITriggerDefinitionRepository>(),
            sp.GetRequiredService<ITriggerFireLedger>(),
            sp.GetRequiredService<IWorkflowRunTrigger>(),
            clock,
            NullLogger<TriggerSchedulerService>.Instance,
            TimeSpan.FromSeconds(30));
        await scheduler.RunPollingCycleAsync();
    }

    private async Task StartAsync(Guid workflowId, Guid triggerId, string fireKey)
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IWorkflowRunTrigger>()
            .StartRunAsync(new WorkflowId(workflowId), EnvironmentName.Prod, new TriggerId(triggerId), fireKey);
    }

    /// <summary>A due schedule trigger starts a run for its workflow, in its tenant, attributed to the trigger (no user), audited by the service account; the same occurrence never starts a second run.</summary>
    [Fact]
    public async Task DueScheduleTrigger_StartsARunInProcess_AttributedToTheTrigger_OnlyOncePerOccurrence()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, userId);
        var triggerId = await CreateCronTriggerAsync(tenantId, workflowId);

        await RunSchedulerCycleAsync();
        await RunSchedulerCycleAsync();

        Assert.Equal(1, await _seed.RunCountAsync(workflowId));
        var run = await _seed.SingleRunAsync(workflowId);
        Assert.Equal(tenantId, run.TenantId);
        Assert.Equal(triggerId, run.TriggerId);
        Assert.Null(run.StartedByUserId);
        Assert.Contains(_host.Logs.Lines, l => l.Contains("trigger-scheduler", StringComparison.Ordinal) && l.Contains("started run", StringComparison.Ordinal) && l.Contains(triggerId.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The anonymous shared-secret webhook route starts a run through the same in-process path; a wrong secret starts nothing.</summary>
    [Fact]
    public async Task WebhookRoute_StartsARunThroughTheSameInProcessPath_AndAWrongSecretStartsNothing()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, userId);
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        var created = await runner.RunAsync(new MultiTenancyTenantId(tenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateWebhookAsync(new WorkflowId(workflowId));
        });
        var triggerId = created.Trigger.TriggerId;
        using var client = _host.CreateClient();

        using (var wrong = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/triggers/{triggerId}/webhook"))
        {
            wrong.Headers.Add("X-Webhook-Secret", "not-the-secret");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wrong)).StatusCode);
        }

        Assert.Equal(0, await _seed.RunCountAsync(workflowId));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/triggers/{triggerId}/webhook") { Content = new StringContent("{}") };
        request.Headers.Add("X-Webhook-Secret", created.WebhookSecret);
        request.Headers.Add("X-Idempotency-Key", "delivery-1");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var run = await _seed.SingleRunAsync(workflowId);
        Assert.Equal(tenantId, run.TenantId);
        Assert.Equal(triggerId, run.TriggerId);
        Assert.Null(run.StartedByUserId);
    }

    /// <summary>
    /// build-opentelemetry: a trigger fire is its own root activity, and the run it starts is a NEW trace whose run-start span carries
    /// an ActivityLink to the fire (so a trigger firing every minute does not glue its runs into one endless trace).
    /// </summary>
    [Fact]
    public async Task TriggerStartedRun_HasItsOwnTrace_LinkedToTheTriggerFire()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, userId);
        var triggerId = await CreateCronTriggerAsync(tenantId, workflowId);
        var stopped = new List<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == AgentPlatform.Observability.Application.Telemetry.TelemetryNames.ActivitySourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => { lock (stopped) { stopped.Add(activity); } },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        await StartAsync(workflowId, triggerId, "otel-fire-1");

        System.Diagnostics.Activity fire;
        System.Diagnostics.Activity runStart;
        lock (stopped)
        {
            fire = Assert.Single(stopped, a => a.OperationName == AgentPlatform.Observability.Application.Telemetry.TelemetryNames.TriggerFireActivity
                && (string?)a.GetTagItem(AgentPlatform.Observability.Application.Telemetry.TelemetryAttributeNames.PlatformTriggerId) == triggerId.ToString());
            runStart = Assert.Single(stopped, a => a.OperationName == AgentPlatform.Observability.Application.Telemetry.TelemetryNames.RunStartActivity);
        }

        Assert.Equal(default, fire.ParentSpanId);
        Assert.Equal(default, runStart.ParentSpanId);
        Assert.NotEqual(fire.TraceId, runStart.TraceId);
        var link = Assert.Single(runStart.Links);
        Assert.Equal(fire.TraceId, link.Context.TraceId);
        Assert.Equal(fire.SpanId, link.Context.SpanId);
    }

    /// <summary>Remove the permission from the account and a due trigger starts no run (and the refusal names the account); restore it and the same occurrence starts.</summary>
    [Fact]
    public async Task WhenTheServicePermissionIsRevoked_TheTriggerStartsNoRun_UntilItIsRestored()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, userId);
        await CreateCronTriggerAsync(tenantId, workflowId);

        Assert.True(await TriggerSeed.RevokeAsync(), "the seeded permission row should exist");
        try
        {
            await RunSchedulerCycleAsync();
            Assert.Equal(0, await _seed.RunCountAsync(workflowId));
            Assert.Contains(_host.Logs.Lines, l => l.Contains("trigger-scheduler", StringComparison.Ordinal) && l.Contains("denied", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await TriggerSeed.RestoreAsync();
        }

        await RunSchedulerCycleAsync();
        Assert.Equal(1, await _seed.RunCountAsync(workflowId));
    }

    /// <summary>A deactivated service account also stops trigger runs.</summary>
    [Fact]
    public async Task WhenTheServiceAccountIsDeactivated_TheTriggerStartsNoRun()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, userId);
        await CreateCronTriggerAsync(tenantId, workflowId);

        await TriggerSeed.SetAccountActiveAsync(false);
        try
        {
            await RunSchedulerCycleAsync();
            Assert.Equal(0, await _seed.RunCountAsync(workflowId));
        }
        finally
        {
            await TriggerSeed.SetAccountActiveAsync(true);
        }
    }

    /// <summary>A trigger of one workflow cannot start another workflow of its tenant, a workflow of another tenant, a deleted workflow, or run when disabled.</summary>
    [Fact]
    public async Task ATriggerCannotStartAnotherWorkflow_AnotherTenantsWorkflow_ADeletedOne_OrRunWhileDisabled()
    {
        var (tenantA, userA) = await _seed.CreateTenantAsync();
        var (tenantB, userB) = await _seed.CreateTenantAsync();
        var (workflowA, _) = await _seed.CreateWorkflowAsync(tenantA, userA);
        var (otherWorkflowA, _) = await _seed.CreateWorkflowAsync(tenantA, userA);
        var (workflowB, _) = await _seed.CreateWorkflowAsync(tenantB, userB);
        var (deletedWorkflowA, _) = await _seed.CreateWorkflowAsync(tenantA, userA, deleted: true);
        var triggerA = await _seed.CreateRawCronTriggerAsync(workflowA, enabled: true);
        var disabledTrigger = await _seed.CreateRawCronTriggerAsync(otherWorkflowA, enabled: false);
        var deletedTrigger = await _seed.CreateRawCronTriggerAsync(deletedWorkflowA, enabled: true);

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartAsync(otherWorkflowA, triggerA, "k1"));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartAsync(workflowB, triggerA, "k2"));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartAsync(otherWorkflowA, disabledTrigger, "k3"));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartAsync(deletedWorkflowA, deletedTrigger, "k4"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(Guid.NewGuid(), triggerA, "k5"));

        Assert.Equal(0, await _seed.RunCountAsync(otherWorkflowA));
        Assert.Equal(0, await _seed.RunCountAsync(workflowB));
        Assert.Equal(0, await _seed.RunCountAsync(workflowA));
        Assert.Equal(0, await _seed.RunCountAsync(deletedWorkflowA));

        // The legitimate pairing still works, in its own tenant.
        await StartAsync(workflowA, triggerA, "k6");
        Assert.Equal(tenantA, (await _seed.SingleRunAsync(workflowA)).TenantId);
    }

    /// <summary>The same occurrence started twice starts one run; a different occurrence starts another.</summary>
    [Fact]
    public async Task RetryingTheSameOccurrence_StartsOneRun_ADifferentOccurrenceStartsAnother()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, _) = await _seed.CreateWorkflowAsync(tenantId, userId);
        var trigger = await _seed.CreateRawCronTriggerAsync(workflowId, enabled: true);

        await StartAsync(workflowId, trigger, "occurrence-1");
        await StartAsync(workflowId, trigger, "occurrence-1");
        Assert.Equal(1, await _seed.RunCountAsync(workflowId));

        await StartAsync(workflowId, trigger, "occurrence-2");
        Assert.Equal(2, await _seed.RunCountAsync(workflowId));
    }

    /// <summary>A start that fails (nothing promoted) releases its occurrence, so the retry after the fix starts the run.</summary>
    [Fact]
    public async Task AFailedStart_ReleasesTheOccurrence_SoTheRetryStartsTheRun()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var (workflowId, versionId) = await _seed.CreateWorkflowAsync(tenantId, userId, promoted: false);
        var trigger = await _seed.CreateRawCronTriggerAsync(workflowId, enabled: true);

        await Assert.ThrowsAsync<WorkflowNotPromotedException>(() => StartAsync(workflowId, trigger, "occurrence-1"));
        Assert.Equal(0, await _seed.RunCountAsync(workflowId));

        await using (var connection = new Microsoft.Data.SqlClient.SqlConnection(TestDatabase.ConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);";
            command.Parameters.AddWithValue("@W", workflowId);
            command.Parameters.AddWithValue("@V", versionId);
            await command.ExecuteNonQueryAsync();
        }

        await StartAsync(workflowId, trigger, "occurrence-1");
        Assert.Equal(1, await _seed.RunCountAsync(workflowId));
    }
}
