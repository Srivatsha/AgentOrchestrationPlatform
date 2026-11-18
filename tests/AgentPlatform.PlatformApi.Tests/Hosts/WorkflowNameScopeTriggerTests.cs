// File: WorkflowNameScopeTriggerTests.cs
// build-workflow-names-per-project: with two projects of one tenant each holding a workflow of the SAME name, a trigger still
// starts exactly the workflow it belongs to. On the real Platform API host, real database, real permission checks and the real
// run-start service (dispatch goes to a private, unserved Durable Task schema, so started runs stay inert):
//   * firing project A's webhook starts a run of A's workflow only, and B's workflow stays untouched until B's own webhook fires;
//   * one scheduler cycle over a due cron trigger in each project starts exactly one run per workflow, each carrying its own trigger.
// Triggers address their workflow by id, never by name, so a repeated name cannot redirect a run.

using System.Net;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MultiTenancyTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Trigger-to-run with duplicate workflow names across projects; see this file's header.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class WorkflowNameScopeTriggerTests : IClassFixture<WorkflowNameScopeTriggerTests.HostFixture>, IAsyncLifetime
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
    public WorkflowNameScopeTriggerTests(HostFixture fixture) => _host = fixture.Host;

    /// <inheritdoc />
    public Task InitializeAsync() => TriggerSeed.RestoreAsync();

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await TriggerSeed.RestoreAsync();
        await _seed.CleanupAsync();
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>Seeds a tenant with two projects and a promoted workflow of the identical name in each.</summary>
    private async Task<(Guid TenantId, Guid WfA, Guid WfB)> SeedDuplicatesAsync()
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var projectA = await _seed.CreateProjectAsync(tenantId, userId, "Alpha-" + tag);
        var projectB = await _seed.CreateProjectAsync(tenantId, userId, "Beta-" + tag);
        var shared = "Nightly-Sync-" + tag;
        var (wfA, _) = await _seed.CreateWorkflowAsync(tenantId, userId, name: shared, projectId: projectA);
        var (wfB, _) = await _seed.CreateWorkflowAsync(tenantId, userId, name: shared, projectId: projectB);
        return (tenantId, wfA, wfB);
    }

    /// <summary>Creates a webhook trigger through the real admin service, inside the tenant's scope.</summary>
    private async Task<(Guid TriggerId, string Secret)> CreateWebhookAsync(Guid tenantId, Guid workflowId)
    {
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        var created = await runner.RunAsync(new MultiTenancyTenantId(tenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateWebhookAsync(new WorkflowId(workflowId));
        });
        return (created.Trigger.TriggerId, created.WebhookSecret);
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

    /// <summary>Posts the shared-secret webhook of a trigger.</summary>
    private async Task<HttpStatusCode> FireWebhookAsync(Guid triggerId, string secret, string deliveryKey)
    {
        using var client = _host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/triggers/{triggerId}/webhook") { Content = new StringContent("{}") };
        request.Headers.Add("X-Webhook-Secret", secret);
        request.Headers.Add("X-Idempotency-Key", deliveryKey);
        return (await client.SendAsync(request)).StatusCode;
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

    /// <summary>Each project's webhook starts a run of its own workflow only, even though both workflows carry the same name.</summary>
    [Fact]
    public async Task Webhook_OfEachSameNamedWorkflow_StartsARunOfThatWorkflowOnly()
    {
        var (tenantId, wfA, wfB) = await SeedDuplicatesAsync();
        var (triggerA, secretA) = await CreateWebhookAsync(tenantId, wfA);
        var (triggerB, secretB) = await CreateWebhookAsync(tenantId, wfB);

        Assert.Equal(HttpStatusCode.OK, await FireWebhookAsync(triggerA, secretA, "delivery-a"));

        Assert.Equal(1, await _seed.RunCountAsync(wfA));
        Assert.Equal(0, await _seed.RunCountAsync(wfB));
        var runA = await _seed.SingleRunAsync(wfA);
        Assert.Equal(tenantId, runA.TenantId);
        Assert.Equal(triggerA, runA.TriggerId);

        Assert.Equal(HttpStatusCode.OK, await FireWebhookAsync(triggerB, secretB, "delivery-b"));

        Assert.Equal(1, await _seed.RunCountAsync(wfA));
        Assert.Equal(1, await _seed.RunCountAsync(wfB));
        Assert.Equal(triggerB, (await _seed.SingleRunAsync(wfB)).TriggerId);
    }

    /// <summary>One scheduler cycle over a due cron trigger in each project starts exactly one run per workflow, attributed to that workflow's own trigger.</summary>
    [Fact]
    public async Task DueCronTriggers_OfSameNamedWorkflows_EachStartOneRunOfTheirOwnWorkflow()
    {
        var (tenantId, wfA, wfB) = await SeedDuplicatesAsync();
        var triggerA = await CreateCronTriggerAsync(tenantId, wfA);
        var triggerB = await CreateCronTriggerAsync(tenantId, wfB);

        await RunSchedulerCycleAsync();
        await RunSchedulerCycleAsync();

        Assert.Equal(1, await _seed.RunCountAsync(wfA));
        Assert.Equal(1, await _seed.RunCountAsync(wfB));
        Assert.Equal(triggerA, (await _seed.SingleRunAsync(wfA)).TriggerId);
        Assert.Equal(triggerB, (await _seed.SingleRunAsync(wfB)).TriggerId);
    }
}
