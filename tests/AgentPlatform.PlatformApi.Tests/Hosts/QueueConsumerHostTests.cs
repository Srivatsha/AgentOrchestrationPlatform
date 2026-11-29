// File: QueueConsumerHostTests.cs
// The queue consumer proven on the REAL Platform API host against the real database (no fakes anywhere in the path): the real trigger admin service, the real Queues services acting
// as the queue-consumer SERVICE account (permission checked in the database), the real start-run seam and run-start service (quota guard, promoted-version rule, idempotency),
// the real link store, the real stale-claim sweep and the real audit writer. The only thing not real is the orchestration engine: the Durable Task schema is private and unserved,
// so a started run stays inert, and "the Runner finished the run" is written with the Runner's own guarded SQL (Status/CompletedAt/RunOutputs).
//   - Queue trigger rules: a queue of another project or tenant is the same refusal as a missing one; the limit is capped by the tenant ceiling; delete is soft and the worker ignores it;
//   - end to end: one run per item with the item as input, attributed to the trigger and the queue-consumer account; the finished run completes the item; the next item starts;
//   - the retry limit ends Failed with the error text and the run id readable through the queue management read; quota and promotion refusals never consume a retry;
//   - a worker crash after the claim is recovered by the sweep; two cycles racing (and two hosts under the lease) never start two runs for one item;
//   - revoking svc.queues.consume stops claiming;
//   - the start seam ties each acting account to its own trigger type (queue-consumer: Queue only; trigger-scheduler: Cron and Webhook only) and replaying the same (item, attempt) key starts one run.
// The Runner's real finalisation of a run (its guarded recorder) is REPLICATED BY HAND in FinishRunAsync below, so a change to the Runner's recorder would not be caught by these tests.
// Tenants, projects, workflows and queues are created per test and removed at the end.

using System.Data;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueueConsumer.Infrastructure;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using MultiTenancyTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;
using TriggerId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.TriggerId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>The queue consumer on the real Platform API host.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class QueueConsumerHostTests : IClassFixture<QueueConsumerHostTests.HostFixture>, IAsyncLifetime
{
    /// <summary>One host without background services (cycles are run by hand, deterministically).</summary>
    public sealed class HostFixture : IDisposable
    {
        /// <summary>Creates the fixture.</summary>
        public HostFixture() => Host = new PlatformHostFactory(backgroundServices: false);

        /// <summary>Gets the host.</summary>
        public PlatformHostFactory Host { get; }

        /// <inheritdoc />
        public void Dispose() => Host.Dispose();
    }

    private static readonly Guid ConsumerAccountId = new("3F0A7C10-0000-4000-8000-000000000003");
    private readonly PlatformHostFactory _host;
    private readonly TriggerSeed _seed = new();
    private readonly List<Guid> _tenants = new();

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host.</param>
    public QueueConsumerHostTests(HostFixture fixture) => _host = fixture.Host;

    /// <inheritdoc />
    public Task InitializeAsync() => RestoreConsumerPermissionAsync();

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await RestoreConsumerPermissionAsync();
        foreach (var tenant in _tenants)
        {
            try
            {
                await ExecAsync(@"
                    UPDATE registry.Triggers SET IsEnabled = 0 WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
                    DELETE FROM queues.QueueItemRuns WHERE ItemId IN (SELECT i.ItemId FROM queues.QueueItems i JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.TenantId = @T);
                    DELETE FROM queues.QueueItems WHERE QueueId IN (SELECT QueueId FROM queues.WorkQueues WHERE TenantId = @T);
                    DELETE FROM queues.WorkQueues WHERE TenantId = @T;
                    DELETE FROM execution.RunOutputs WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);",
                    ("@T", tenant));
            }
            catch (SqlException)
            {
            }
        }

        await _seed.CleanupAsync();
    }

    // ---------------------------------------------------------------- SQL helpers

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

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)result;
    }

    private static Task RestoreConsumerPermissionAsync() => ExecAsync(
        "IF NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = 'svc.queues.consume') INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@A, 'svc.queues.consume');",
        ("@A", ConsumerAccountId));

    /// <summary>A tenant (with quota row), an author, an optional project and a promoted workflow in it.</summary>
    private sealed record World(Guid TenantId, Guid UserId, Guid? ProjectId, Guid WorkflowId, Guid VersionId);

    private async Task<World> CreateWorldAsync(bool withProject = true, bool promoted = true)
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        _tenants.Add(tenantId);
        var projectId = withProject ? await _seed.CreateProjectAsync(tenantId, userId, $"QC project {Guid.NewGuid():N}") : (Guid?)null;
        var (workflowId, versionId) = await _seed.CreateWorkflowAsync(tenantId, userId, promoted: promoted, projectId: projectId);
        return new World(tenantId, userId, projectId, workflowId, versionId);
    }

    private async Task<Guid> CreateQueueAsync(Guid tenantId, Guid? projectId, int maxRetries = 3)
    {
        var queueId = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name, MaxRetries) VALUES (@Q, @T, @P, @N, @R);",
            ("@Q", queueId), ("@T", tenantId), ("@P", projectId), ("@N", $"QC queue {queueId:N}"), ("@R", maxRetries));
        return queueId;
    }

    private static async Task<Guid> AddItemAsync(Guid queueId, string content, string? reference = null)
    {
        var itemId = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt) VALUES (@I, @Q, 1, 0, @C, @R, 0, SYSUTCDATETIME());",
            ("@I", itemId), ("@Q", queueId), ("@C", content), ("@R", reference));
        return itemId;
    }

    private async Task<Guid> CreateQueueTriggerAsync(World w, Guid queueId, int? limit = null)
    {
        var created = await InTenantAsync(w.TenantId, svc => svc.CreateQueueAsync(new WorkflowId(w.WorkflowId), queueId, limit));
        return created.Trigger.TriggerId;
    }

    private async Task<T> InTenantAsync<T>(Guid tenantId, Func<ITriggerAdminService, Task<T>> work)
    {
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        return await runner.RunAsync(new MultiTenancyTenantId(tenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<ITriggerAdminService>());
        });
    }

    private async Task CycleAsync()
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(CancellationToken.None);
    }

    /// <summary>Runs <paramref name="count"/> cycles that start at the SAME moment: every cycle (and its scope) is built first on its own dedicated thread, then one gate releases them together.</summary>
    private async Task RaceCyclesAsync(int count)
    {
        using var gate = new ManualResetEventSlim(false);
        var ready = new CountdownEvent(count);
        var tasks = Enumerable.Range(0, count).Select(_ => Task.Factory.StartNew(async () =>
        {
            using var scope = _host.Services.CreateScope();
            var cycle = scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>();
            ready.Signal();
            gate.Wait();
            await cycle.RunCycleAsync(CancellationToken.None);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(30)), "every racing cycle must be ready before the gate opens");
        gate.Set();
        await Task.WhenAll(tasks);
    }

    private static async Task<(byte Status, int Retries, string? Error)> ItemAsync(Guid itemId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StatusId, RetryCount, ExceptionMessage FROM queues.QueueItems WHERE ItemId = @I;";
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetByte(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    private static async Task<List<Guid>> RunsOfItemAsync(Guid itemId)
    {
        var runs = new List<Guid>();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId FROM queues.QueueItemRuns WHERE ItemId = @I ORDER BY Attempt;";
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            runs.Add(reader.GetGuid(0));
        }

        return runs;
    }

    /// <summary>Writes the end of a run exactly like the Runner's guarded recorder does (status, CompletedAt, first output wins).</summary>
    private static Task FinishRunAsync(Guid runId, string status, string? outputJson, string? errorDetail = null) => ExecAsync(@"
        UPDATE execution.RunHistory SET Status = @S, StartedAt = COALESCE(StartedAt, SYSUTCDATETIME()), CompletedAt = COALESCE(CompletedAt, SYSUTCDATETIME())
        WHERE RunId = @R AND Status NOT IN ('Completed', 'Failed', 'Cancelled');
        IF (@O IS NOT NULL OR @D IS NOT NULL) AND NOT EXISTS (SELECT 1 FROM execution.RunOutputs WHERE RunId = @R) INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson, ErrorCategory, ErrorDetail) VALUES (@R, @O, CASE WHEN @D IS NULL THEN NULL ELSE 'ToolFailure' END, @D);",
        ("@R", runId), ("@S", status), ("@O", outputJson), ("@D", errorDetail));

    private static Task<int> AuditCountAsync(Guid tenantId, string eventType) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = @E;", ("@T", tenantId), ("@E", eventType));

    // ---------------------------------------------------------------- trigger rules

    /// <summary>A queue of another project, another tenant, or none at all is the same refusal; a queue of the workflow's own project is accepted with the default limit of 1.</summary>
    [Fact]
    public async Task CreateQueueTrigger_RefusesAnotherProjectAndAnotherTenant_WithTheSameAnswerAsAMissingQueue()
    {
        var a = await CreateWorldAsync();
        var otherProject = await _seed.CreateProjectAsync(a.TenantId, a.UserId, $"QC other project {Guid.NewGuid():N}");
        var foreign = await CreateWorldAsync();

        var ownQueue = await CreateQueueAsync(a.TenantId, a.ProjectId);
        var otherProjectQueue = await CreateQueueAsync(a.TenantId, otherProject);
        var tenantLevelQueue = await CreateQueueAsync(a.TenantId, null);
        var foreignQueue = await CreateQueueAsync(foreign.TenantId, foreign.ProjectId);

        var ok = await InTenantAsync(a.TenantId, s => s.CreateQueueAsync(new WorkflowId(a.WorkflowId), ownQueue, null));
        Assert.Equal("Queue", ok.Trigger.TriggerType);
        Assert.Equal(1, ok.Trigger.MaxConcurrency);
        Assert.Equal(ownQueue, ok.Trigger.QueueId);

        var messages = new List<string>();
        foreach (var bad in new[] { otherProjectQueue, tenantLevelQueue, foreignQueue, Guid.NewGuid() })
        {
            var ex = await Assert.ThrowsAsync<QueueTargetNotFoundException>(() => InTenantAsync(a.TenantId, s => s.CreateQueueAsync(new WorkflowId(a.WorkflowId), bad, 1)));
            messages.Add(ex.Message);
        }

        Assert.Single(messages.Distinct());
        Assert.Single(await InTenantAsync(a.TenantId, s => s.ListAsync(new WorkflowId(a.WorkflowId))));
    }

    /// <summary>The limit must be at least 1 and at most the tenant's ceiling (default 5); enabling re-checks the queue's project.</summary>
    [Fact]
    public async Task QueueTrigger_LimitIsCappedByTheTenantCeiling_AndEnableRechecksTheTarget()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);

        await Assert.ThrowsAsync<TriggerLimitAboveCeilingException>(() => InTenantAsync(w.TenantId, s => s.CreateQueueAsync(new WorkflowId(w.WorkflowId), queueId, 6)));
        await Assert.ThrowsAsync<ArgumentException>(() => InTenantAsync(w.TenantId, s => s.CreateQueueAsync(new WorkflowId(w.WorkflowId), queueId, 0)));
        await ExecAsync("UPDATE tenancy.TenantQuotas SET MaxQueueTriggerConcurrency = 2 WHERE TenantId = @T;", ("@T", w.TenantId));
        await Assert.ThrowsAsync<TriggerLimitAboveCeilingException>(() => InTenantAsync(w.TenantId, s => s.CreateQueueAsync(new WorkflowId(w.WorkflowId), queueId, 3)));
        var created = await InTenantAsync(w.TenantId, s => s.CreateQueueAsync(new WorkflowId(w.WorkflowId), queueId, 2));
        Assert.Equal(2, created.Trigger.MaxConcurrency);
        await Assert.ThrowsAsync<TriggerLimitAboveCeilingException>(() => InTenantAsync(w.TenantId, s => s.UpdateQueueTriggerAsync(new WorkflowId(w.WorkflowId), new TriggerId(created.Trigger.TriggerId), 3)));
        var changed = await InTenantAsync(w.TenantId, s => s.UpdateQueueTriggerAsync(new WorkflowId(w.WorkflowId), new TriggerId(created.Trigger.TriggerId), 1));
        Assert.Equal(1, changed!.MaxConcurrency);

        // The queue moves to another project: enabling the (disabled) trigger is refused.
        await InTenantAsync(w.TenantId, s => s.SetEnabledAsync(new WorkflowId(w.WorkflowId), new TriggerId(created.Trigger.TriggerId), false));
        var elsewhere = await _seed.CreateProjectAsync(w.TenantId, w.UserId, $"QC moved to {Guid.NewGuid():N}");
        await ExecAsync("UPDATE queues.WorkQueues SET ProjectId = @P WHERE QueueId = @Q;", ("@P", elsewhere), ("@Q", queueId));
        await Assert.ThrowsAsync<QueueTargetNotFoundException>(() => InTenantAsync(w.TenantId, s => s.SetEnabledAsync(new WorkflowId(w.WorkflowId), new TriggerId(created.Trigger.TriggerId), true)));
    }

    /// <summary>Delete is soft, works for any trigger type, hides the trigger from the list and the worker, and keeps the row for run history.</summary>
    [Fact]
    public async Task Delete_IsSoft_AndTheWorkerIgnoresADeletedTrigger()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var itemId = await AddItemAsync(queueId, "{}");
        var triggerId = await CreateQueueTriggerAsync(w, queueId);
        var cron = (await InTenantAsync(w.TenantId, s => s.CreateCronAsync(new WorkflowId(w.WorkflowId), "0 3 * * *"))).Trigger.TriggerId;

        Assert.NotNull(await InTenantAsync(w.TenantId, s => s.DeleteAsync(new WorkflowId(w.WorkflowId), new TriggerId(triggerId))));
        Assert.NotNull(await InTenantAsync(w.TenantId, s => s.DeleteAsync(new WorkflowId(w.WorkflowId), new TriggerId(cron))));
        Assert.Null(await InTenantAsync(w.TenantId, s => s.DeleteAsync(new WorkflowId(w.WorkflowId), new TriggerId(cron))));

        Assert.Empty(await InTenantAsync(w.TenantId, s => s.ListAsync(new WorkflowId(w.WorkflowId))));
        Assert.Equal(2, await ScalarAsync<int>("SELECT COUNT(*) FROM registry.Triggers WHERE WorkflowId = @W AND DeletedAt IS NOT NULL AND IsEnabled = 0;", ("@W", w.WorkflowId)));

        await CycleAsync();
        Assert.Equal((byte)1, (await ItemAsync(itemId)).Status);
        Assert.Equal(0, await _seed.RunCountAsync(w.WorkflowId));
    }

    // ---------------------------------------------------------------- end to end

    /// <summary>A Queue trigger starts one run per item (limit 1 at a time) with the item as input, attributed to the trigger; the finished run completes its item and the next item starts. Audited.</summary>
    [Fact]
    public async Task EndToEnd_OneRunPerItem_ItemAsInput_OutcomeLandsOnTheItem_AndItIsAudited()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var first = await AddItemAsync(queueId, "{\"invoice\":\"A-1\",\"total\":120.5}", "INV-A1");
        var second = await AddItemAsync(queueId, "{\"invoice\":\"A-2\"}", "INV-A2");
        var triggerId = await CreateQueueTriggerAsync(w, queueId);

        await CycleAsync();
        await CycleAsync();   // the limit of 1: nothing more starts while the first run is active

        Assert.Equal(1, await _seed.RunCountAsync(w.WorkflowId));
        var run = await _seed.SingleRunAsync(w.WorkflowId);
        Assert.Equal(w.TenantId, run.TenantId);
        Assert.Equal(triggerId, run.TriggerId);
        Assert.Null(run.StartedByUserId);
        var startedItem = (await ItemAsync(first)).Status == 2 ? first : second;
        var runs = await RunsOfItemAsync(startedItem);
        var runId = Assert.Single(runs);
        var input = await ScalarAsync<string>("SELECT InputPayloadJson FROM execution.RunInputs WHERE RunId = @R;", ("@R", runId));
        using (var doc = System.Text.Json.JsonDocument.Parse(input))
        {
            Assert.Equal(startedItem.ToString(), doc.RootElement.GetProperty("item").GetProperty("id").GetString());
            Assert.Equal(queueId.ToString(), doc.RootElement.GetProperty("item").GetProperty("queueId").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("item").GetProperty("attempt").GetInt32());
            Assert.StartsWith("INV-A", doc.RootElement.GetProperty("item").GetProperty("reference").GetString(), StringComparison.Ordinal);
            Assert.StartsWith("A-", doc.RootElement.GetProperty("payload").GetProperty("invoice").GetString(), StringComparison.Ordinal);
        }

        await FinishRunAsync(runId, "Completed", "{\"FinalNodeId\":\"end\",\"Succeeded\":true}");
        await CycleAsync();

        Assert.Equal((byte)3, (await ItemAsync(startedItem)).Status);
        var other = startedItem == first ? second : first;
        Assert.Equal((byte)2, (await ItemAsync(other)).Status);
        Assert.Equal(2, await _seed.RunCountAsync(w.WorkflowId));
        Assert.Equal(2, await AuditCountAsync(w.TenantId, "queues.item.run-started"));
        Assert.Equal(1, await AuditCountAsync(w.TenantId, "queues.item.succeeded"));
        Assert.Contains(_host.Logs.Lines, l => l.Contains("queue-consumer", StringComparison.Ordinal) && l.Contains("started run", StringComparison.Ordinal));
    }

    /// <summary>A failing (System) run is retried as a NEW run (attempt 2); after the limit the item stays Failed with the error and the last run id, readable through the queue management read.</summary>
    [Fact]
    public async Task RetryLimit_EndsFailed_WithTheErrorAndRunIdVisibleThroughTheItemRead()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId, maxRetries: 2);
        var itemId = await AddItemAsync(queueId, "{\"x\":1}");
        await CreateQueueTriggerAsync(w, queueId);

        await CycleAsync();
        var firstRun = Assert.Single(await RunsOfItemAsync(itemId));
        await FinishRunAsync(firstRun, "Failed", null, "Total mismatch Password=hunter2hunter2");
        await CycleAsync();   // fails the item (retry 1, back to New) and, in the same cycle, claims it again with a new run

        var runs = await RunsOfItemAsync(itemId);
        Assert.Equal(2, runs.Count);
        Assert.NotEqual(runs[0], runs[1]);
        Assert.Equal(1, (await ItemAsync(itemId)).Retries);
        await FinishRunAsync(runs[1], "Failed", null, "Total mismatch Password=hunter2hunter2");
        await CycleAsync();

        var (status, retries, error) = await ItemAsync(itemId);
        Assert.Equal((byte)4, status);
        Assert.Equal(2, retries);
        Assert.Contains("Total mismatch", error, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2hunter2", error, StringComparison.Ordinal);
        Assert.Contains(runs[1].ToString(), error, StringComparison.Ordinal);
        Assert.Equal(2, (await RunsOfItemAsync(itemId)).Count);

        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        var page = await runner.RunAsync(new MultiTenancyTenantId(w.TenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IWorkQueueManagementService>().ListItemsPageAsync(queueId, 0, 50);
        });
        var shown = Assert.Single(page.Items);
        Assert.Equal(runs[1], shown.LastRunId);
        Assert.Equal(2, shown.RunAttempts);
        Assert.Equal("Failed", shown.StatusName);
        Assert.Contains("Total mismatch", shown.ExceptionMessage, StringComparison.Ordinal);
        Assert.Equal(2, await AuditCountAsync(w.TenantId, "queues.item.failed"));
    }

    /// <summary>Tenant quota at the boundary: the start that does not fit is given back without a retry, the run that fits runs, and the deferred item goes once a slot frees.</summary>
    [Fact]
    public async Task TenantQuota_AtTheBoundary_DefersWithoutConsumingARetry()
    {
        var w = await CreateWorldAsync();
        await ExecAsync("UPDATE tenancy.TenantQuotas SET MaxActiveRuns = 1 WHERE TenantId = @T;", ("@T", w.TenantId));
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var a = await AddItemAsync(queueId, "{\"n\":1}");
        var b = await AddItemAsync(queueId, "{\"n\":2}");
        await CreateQueueTriggerAsync(w, queueId, 2);

        await CycleAsync();

        Assert.Equal(1, await _seed.RunCountAsync(w.WorkflowId));
        var states = new[] { await ItemAsync(a), await ItemAsync(b) };
        Assert.Single(states, s => s.Status == 2);
        var deferred = Assert.Single(states, s => s.Status == 1);
        Assert.Equal(0, deferred.Retries);
        Assert.Null(deferred.Error);
        Assert.Equal(1, await AuditCountAsync(w.TenantId, "queues.item.deferred"));
        var running = (await ItemAsync(a)).Status == 2 ? a : b;
        var runId = Assert.Single(await RunsOfItemAsync(running));

        await FinishRunAsync(runId, "Completed", "{\"Succeeded\":true}");
        await CycleAsync();

        Assert.Equal(2, await _seed.RunCountAsync(w.WorkflowId));
        Assert.Equal((byte)3, (await ItemAsync(running)).Status);
        var other = running == a ? b : a;
        Assert.Equal((byte)2, (await ItemAsync(other)).Status);
        Assert.Equal(0, (await ItemAsync(other)).Retries);
    }

    /// <summary>A workflow that is not promoted to the served environment starts nothing, consumes no retry, and the item stays New.</summary>
    [Fact]
    public async Task NotPromotedWorkflow_StartsNothing_AndConsumesNoRetry()
    {
        var w = await CreateWorldAsync(promoted: false);
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var itemId = await AddItemAsync(queueId, "{}");
        await CreateQueueTriggerAsync(w, queueId);

        await CycleAsync();
        await CycleAsync();

        Assert.Equal(0, await _seed.RunCountAsync(w.WorkflowId));
        var item = await ItemAsync(itemId);
        Assert.Equal((byte)1, item.Status);
        Assert.Equal(0, item.Retries);
        Assert.Empty(await RunsOfItemAsync(itemId));
        Assert.True(await AuditCountAsync(w.TenantId, "queues.item.deferred") >= 1);
    }

    /// <summary>A worker that crashed after the claim (no link, no run) is recovered by the sweep once the claim is stale, and the item then runs once.</summary>
    [Fact]
    public async Task WorkerCrashBetweenClaimAndStart_IsRecoveredBySweep_AndTheItemRunsOnce()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var itemId = await AddItemAsync(queueId, "{\"n\":1}");
        var triggerId = await CreateQueueTriggerAsync(w, queueId);

        // The crash: the item was claimed under the trigger (as the worker would) and the process died before anything else happened.
        var scope = _host.Services.GetRequiredService<IQueueConsumerScope>();
        var claimed = await scope.RunAsync(w.TenantId, s => s.Operations.ClaimNextWithinLimitAsync(queueId, triggerId, w.TenantId, 1), default);
        Assert.Equal(itemId, claimed!.ItemId);
        await ExecAsync("UPDATE queues.QueueItems SET StartedAt = DATEADD(MINUTE, -30, SYSUTCDATETIME()) WHERE ItemId = @I;", ("@I", itemId));

        await CycleAsync();

        var item = await ItemAsync(itemId);
        Assert.Equal((byte)2, item.Status);
        Assert.Equal(1, item.Retries);
        Assert.Single(await RunsOfItemAsync(itemId));
        Assert.Equal(1, await _seed.RunCountAsync(w.WorkflowId));
        Assert.Equal(1, await AuditCountAsync(w.TenantId, "queues.item.recovered"));
    }

    /// <summary>Two worker cycles racing (a lease hand-over stand-in) never start two runs for one item or exceed the limit.</summary>
    [Fact]
    public async Task TwoCyclesRacing_NeverStartTwoRunsForOneItem_OrExceedTheLimit()
    {
        var w = await CreateWorldAsync();
        await ExecAsync("UPDATE tenancy.TenantQuotas SET MaxQueueTriggerConcurrency = 10 WHERE TenantId = @T;", ("@T", w.TenantId));
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var items = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            items.Add(await AddItemAsync(queueId, "{\"n\":" + i + "}"));
        }

        await CreateQueueTriggerAsync(w, queueId, 6);

        await RaceCyclesAsync(4);
        await RaceCyclesAsync(4);

        var inProgress = 0;
        var totalRuns = 0;
        foreach (var item in items)
        {
            var runs = await RunsOfItemAsync(item);
            Assert.True(runs.Count <= 1, "an item must never have two runs in flight");
            totalRuns += runs.Count;
            inProgress += (await ItemAsync(item)).Status == 2 ? 1 : 0;
        }

        Assert.Equal(6, inProgress);
        Assert.Equal(6, totalRuns);
        Assert.Equal(6, await _seed.RunCountAsync(w.WorkflowId));
    }

    /// <summary>Two real Platform API hosts with background services: exactly one leads the queue worker, and every item still gets exactly one run.</summary>
    [Fact]
    public async Task TwoHosts_UnderTheLease_StartExactlyOneRunPerItem()
    {
        var w = await CreateWorldAsync();
        await ExecAsync("UPDATE tenancy.TenantQuotas SET MaxQueueTriggerConcurrency = 10 WHERE TenantId = @T;", ("@T", w.TenantId));
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var items = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            items.Add(await AddItemAsync(queueId, "{\"n\":" + i + "}"));
        }

        await CreateQueueTriggerAsync(w, queueId, 5);

        using var hostA = new PlatformHostFactory(backgroundServices: true);
        using var hostB = new PlatformHostFactory(backgroundServices: true);
        var a = hostA.Services.GetRequiredService<QueueConsumerHostedService>();
        var b = hostB.Services.GetRequiredService<QueueConsumerHostedService>();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && await _seed.RunCountAsync(w.WorkflowId) < 5)
        {
            await Task.Delay(100);
        }

        // What matters first: every item has exactly one run, whichever host started it.
        Assert.Equal(5, await _seed.RunCountAsync(w.WorkflowId));
        foreach (var item in items)
        {
            Assert.Single(await RunsOfItemAsync(item));
        }

        // Leadership is asserted only once it is stable: exactly one leader on three consecutive samples (polled, never read after a fixed delay).
        var stable = 0;
        var leadershipDeadline = DateTime.UtcNow.AddSeconds(30);
        while (stable < 3 && DateTime.UtcNow < leadershipDeadline)
        {
            stable = a.IsLeader ^ b.IsLeader ? stable + 1 : 0;
            await Task.Delay(200);
        }

        Assert.True(stable >= 3, "exactly one host leads the queue worker");
        Assert.Equal(5, await _seed.RunCountAsync(w.WorkflowId));
        foreach (var item in items)
        {
            Assert.Single(await RunsOfItemAsync(item));
        }
    }

    /// <summary>With svc.queues.consume removed from the queue-consumer account nothing is claimed; with it restored the item runs.</summary>
    [Fact]
    public async Task RevokingTheConsumerPermission_StopsClaiming()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var itemId = await AddItemAsync(queueId, "{}");
        await CreateQueueTriggerAsync(w, queueId);

        await ExecAsync("DELETE FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = 'svc.queues.consume';", ("@A", ConsumerAccountId));
        try
        {
            await CycleAsync();
            Assert.Equal((byte)1, (await ItemAsync(itemId)).Status);
            Assert.Equal(0, await _seed.RunCountAsync(w.WorkflowId));
            // The denial is account-wide: the audit row belongs to whichever trigger the cycle reached first, so look for it by reason and time.
            Assert.True(await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'queues.item.deferred' AND ReasonCode = 'CONSUMER_DENIED' AND OccurredAtUtc > @S;", ("@S", DateTime.UtcNow.AddMinutes(-2))) >= 1);
        }
        finally
        {
            await RestoreConsumerPermissionAsync();
        }

        await CycleAsync();
        Assert.Equal((byte)2, (await ItemAsync(itemId)).Status);
        Assert.Equal(1, await _seed.RunCountAsync(w.WorkflowId));
    }

    /// <summary>A Queue trigger id cannot start a run through the anonymous webhook route: it answers the same 401 as any trigger that is not a webhook.
    /// A Queue trigger has NO shared secret (its configuration is only queueId and maxConcurrency), so there is no "correct secret" to present: a wrong secret is the only case the route can see.
    /// The unit test QueueTriggerTests covers the correct-secret case at the trigger level (a secret hash planted in the configuration and supplied correctly still never fires).</summary>
    [Fact]
    public async Task QueueTrigger_CannotBeFiredThroughTheWebhookRoute()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var triggerId = await CreateQueueTriggerAsync(w, queueId);

        using var client = _host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/triggers/{triggerId}/webhook") { Content = new StringContent("{}") };
        request.Headers.Add("X-Webhook-Secret", "anything");
        using var response = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await _seed.RunCountAsync(w.WorkflowId));
    }

    // ---------------------------------------------------------------- the start seam: account and trigger type, replay

    private async Task<TriggeredRunStartResult> StartThroughTheSeamAsync(World w, Guid triggerId, string key, Guid runId, TriggeredRunActor actor)
    {
        using var scope = _host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITriggeredRunStarter>().StartAsync(
            new TriggeredRunStart(w.TenantId, w.WorkflowId, triggerId, "{}", key, actor, runId), CancellationToken.None);
    }

    /// <summary>QC13: replaying the same (item, attempt) key starts exactly ONE run: the second call answers already-started with the first run's id, even with another reserved run id.</summary>
    [Fact]
    public async Task ReplayingTheSameItemAndAttemptKey_StartsExactlyOneRun()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var triggerId = await CreateQueueTriggerAsync(w, queueId);
        var key = $"queue-item-{Guid.NewGuid():N}-1";
        var consumer = new TriggeredRunActor(ConsumerAccountId, "queue-consumer");

        var first = await StartThroughTheSeamAsync(w, triggerId, key, Guid.NewGuid(), consumer);
        var replay = await StartThroughTheSeamAsync(w, triggerId, key, Guid.NewGuid(), consumer);
        var again = await StartThroughTheSeamAsync(w, triggerId, key, first.RunId, consumer);

        Assert.False(first.AlreadyStarted);
        Assert.True(replay.AlreadyStarted);
        Assert.True(again.AlreadyStarted);
        Assert.Equal(first.RunId, replay.RunId);
        Assert.Equal(first.RunId, again.RunId);
        Assert.Equal(1, await _seed.RunCountAsync(w.WorkflowId));

        // Another attempt of the same item is another key and starts its own run.
        var next = await StartThroughTheSeamAsync(w, triggerId, key.Replace("-1", "-2", StringComparison.Ordinal), Guid.NewGuid(), consumer);
        Assert.False(next.AlreadyStarted);
        Assert.Equal(2, await _seed.RunCountAsync(w.WorkflowId));
    }

    /// <summary>The queue-consumer account may start only on Queue triggers: a Cron or Webhook trigger is refused, and nothing starts.</summary>
    [Fact]
    public async Task QueueConsumerAccount_CannotStartARunOnACronOrWebhookTrigger()
    {
        var w = await CreateWorldAsync();
        var cron = (await InTenantAsync(w.TenantId, s => s.CreateCronAsync(new WorkflowId(w.WorkflowId), "0 3 * * *"))).Trigger.TriggerId;
        var webhook = (await InTenantAsync(w.TenantId, s => s.CreateWebhookAsync(new WorkflowId(w.WorkflowId)))).Trigger.TriggerId;
        var consumer = new TriggeredRunActor(ConsumerAccountId, "queue-consumer");

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartThroughTheSeamAsync(w, cron, $"k-{Guid.NewGuid():N}", Guid.NewGuid(), consumer));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartThroughTheSeamAsync(w, webhook, $"k-{Guid.NewGuid():N}", Guid.NewGuid(), consumer));
        Assert.Equal(0, await _seed.RunCountAsync(w.WorkflowId));
    }

    /// <summary>The trigger-scheduler account may start only on Cron and Webhook triggers: a Queue trigger is refused, a Cron trigger starts; an unknown account is refused for every type.</summary>
    [Fact]
    public async Task TriggerSchedulerAccount_CannotStartARunOnAQueueTrigger_ButCan_OnCron()
    {
        var w = await CreateWorldAsync();
        var queueId = await CreateQueueAsync(w.TenantId, w.ProjectId);
        var queueTrigger = await CreateQueueTriggerAsync(w, queueId);
        var cron = (await InTenantAsync(w.TenantId, s => s.CreateCronAsync(new WorkflowId(w.WorkflowId), "0 3 * * *"))).Trigger.TriggerId;
        var scheduler = new TriggeredRunActor(TriggerSeed.TriggerSchedulerAccountId, "trigger-scheduler");

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StartThroughTheSeamAsync(w, queueTrigger, $"k-{Guid.NewGuid():N}", Guid.NewGuid(), scheduler));
        Assert.Equal(0, await _seed.RunCountAsync(w.WorkflowId));

        var started = await StartThroughTheSeamAsync(w, cron, $"k-{Guid.NewGuid():N}", Guid.NewGuid(), scheduler);
        Assert.False(started.AlreadyStarted);
        Assert.Equal(1, await _seed.RunCountAsync(w.WorkflowId));

        var unknown = new TriggeredRunActor(Guid.NewGuid(), "someone-else");
        Assert.Empty(PlatformApi.InProcess.TriggeredRunStarter.TriggerTypesFor(unknown));
    }
}
