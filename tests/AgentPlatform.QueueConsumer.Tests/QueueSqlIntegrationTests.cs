// File: QueueSqlIntegrationTests.cs
// Real-SQL proof (AGENTPLATFORM_TEST_DATABASE) of the queue consumer's storage rules, with the REAL SqlQueueRunLinkStore, EfQueueMaintenanceService and EfQueueConsumer:
//   - the link reserves attempts that keep rising across claims, refuses a claim that is no longer held, and is dropped only while its run row does not exist;
//   - the set-based reconcile read returns exactly the InProgress items whose CURRENT claim's run is terminal, with what the Runner recorded;
//   - the stale-claim sweep (threat note QC16, ledger C1) recovers a crash between claim and start and a link whose run never appeared, and NEVER touches an item whose current
//     claim has a run row (a run paused on an approval for hours, or finished and not yet reconciled);
//   - the whole cycle over the real stores: a run that crashed (engine says it ended, no status was recorded) and a run that never reached the engine are both recovered and the
//     item is failed and retried; a run that is alive (paused) is left alone, its item stays InProgress.
// Tenants and users are the FIXED test tenants and users of tests/Shared/FixedTestData (queue step 16, owner 2026-11-29): each test holds Test Settings (and Test Isolation as the
// foreign tenant) through TestTenantHold, whose purge removes the workflows, runs, queues, items and triggers the test made. Every workflow, queue and item is fresh per test; the sweep is
// system-wide, so the sweeping tests share one serial collection.

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

using Xunit;

namespace AgentPlatform.QueueConsumer.Tests;

/// <summary>The serial collection for tests that run the system-wide stale-claim sweep.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SweepCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "QueueConsumerSweep";
}

/// <summary>Real-SQL tests of the link store, the live-run-aware sweep and the cycle over the real stores.</summary>
[Collection(SweepCollection.Name)]
public sealed class QueueSqlIntegrationTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    private const string GraphJson = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";

    /// <summary>One seeded world: a tenant, a workflow with a version, a Queue trigger and a queue.</summary>
    private sealed class World
    {
        public Guid TenantId { get; init; }

        public Guid UserId { get; init; }

        public Guid WorkflowId { get; init; }

        public Guid VersionId { get; init; }

        public Guid TriggerId { get; init; }

        public Guid QueueId { get; init; }
    }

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

    private static async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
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
        return result is null or DBNull ? default : (T)result;
    }

    /// <summary>Seeds one world in a held fixed tenant (Test Settings, or Test Isolation when <paramref name="other"/> is true) with one of its fixed users: workflow, version, queue and Queue trigger. No tenant, quota or user is inserted.</summary>
    /// <param name="maxRetries">The queue's retry limit.</param>
    /// <param name="other">True for the other tenant of a cross-tenant check.</param>
    /// <returns>The world.</returns>
    private static async Task<World> SeedWorldAsync(int maxRetries = 5, bool other = false)
    {
        var tenant = other ? FixedTestData.TestIsolation : FixedTestData.TestSettings;
        var w = new World { TenantId = tenant, UserId = TestTenantHold.For(tenant).NextUser(tenant), WorkflowId = Guid.NewGuid(), VersionId = Guid.NewGuid(), TriggerId = Guid.NewGuid(), QueueId = Guid.NewGuid() };
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt) VALUES (@W, @T, @WN, 'queue consumer test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
                VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO queues.WorkQueues (QueueId, TenantId, Name, MaxRetries) VALUES (@Q, @T, @QN, @R);
            INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Queue', @C, 0);",
            ("@T", w.TenantId), ("@U", w.UserId),
            ("@W", w.WorkflowId), ("@WN", $"QC wf {w.WorkflowId:N}"), ("@V", w.VersionId), ("@G", GraphJson), ("@Q", w.QueueId), ("@QN", $"QC queue {w.QueueId:N}"), ("@R", maxRetries),
            ("@Trg", w.TriggerId), ("@C", new QueueTriggerConfig(w.QueueId, 2).ToJson()));
        return w;
    }

    /// <summary>Inserts an InProgress item claimed by the world's trigger at <paramref name="claimedAt"/> and returns its id.</summary>
    private static async Task<Guid> SeedClaimedItemAsync(World w, DateTime claimedAt, string content = "{\"n\":1}")
    {
        var itemId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt) VALUES (@I, @Q, 2, 0, @C, 0, @Trg, SYSUTCDATETIME(), @S);",
            ("@I", itemId), ("@Q", w.QueueId), ("@C", content), ("@Trg", w.TriggerId), ("@S", claimedAt));
        return itemId;
    }

    private static Task SeedRunAsync(World w, Guid runId, string status, string? outputJson = null, string? errorCategory = null, string? errorDetail = null) =>
        ExecAsync(@"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, @Trg, @S, @R2, SYSUTCDATETIME(), CASE WHEN @S IN ('Completed','Failed','Cancelled') THEN SYSUTCDATETIME() END);
            IF @O IS NOT NULL OR @EC IS NOT NULL INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson, ErrorCategory, ErrorDetail) VALUES (@R, @O, @EC, @ED);",
            ("@R", runId), ("@R2", runId.ToString()), ("@T", w.TenantId), ("@V", w.VersionId), ("@Trg", w.TriggerId), ("@S", status), ("@O", outputJson), ("@EC", errorCategory), ("@ED", errorDetail));

    private static IQueueRunLinkStore Links() => new SqlQueueRunLinkStore(TestDatabase.ConnectionString(), TimeProvider.System);

    private static async Task<DateTime> ClaimTimeAsync(Guid itemId) =>
        await ScalarAsync<DateTime>("SELECT StartedAt FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemId));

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

    /// <summary>Attempts keep rising across claims of the same item; a claim that is not held reserves nothing; a duplicate run id is impossible.</summary>
    [Fact]
    public async Task Link_ReservesRisingAttempts_AndRefusesAClaimThatIsNotHeld()
    {
        var w = await SeedWorldAsync();
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-1));
        var links = Links();
        var claimedAt = await ClaimTimeAsync(itemId);

        Assert.Equal(1, await links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt, Guid.NewGuid(), default));
        Assert.Equal(2, await links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt, Guid.NewGuid(), default));
        Assert.Equal(0, await links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt.AddSeconds(1), Guid.NewGuid(), default));
        Assert.Equal(0, await links.ReserveAttemptAsync(itemId, Guid.NewGuid(), claimedAt, Guid.NewGuid(), default));
        var duplicate = Guid.NewGuid();
        Assert.Equal(3, await links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt, duplicate, default));
        await Assert.ThrowsAsync<SqlException>(() => links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt, duplicate, default));
    }

    /// <summary>An unstarted link (no run row) is discarded; the link of a started run is kept.</summary>
    [Fact]
    public async Task Link_DiscardRemovesOnlyAnUnstartedReservation()
    {
        var w = await SeedWorldAsync();
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-1));
        var claimedAt = await ClaimTimeAsync(itemId);
        var links = Links();
        var unstarted = Guid.NewGuid();
        var started = Guid.NewGuid();
        await links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt, unstarted, default);
        await links.ReserveAttemptAsync(itemId, w.TriggerId, claimedAt, started, default);
        await SeedRunAsync(w, started, "Running");

        await links.DiscardUnstartedAsync(unstarted, default);
        await links.DiscardUnstartedAsync(started, default);

        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItemRuns WHERE RunId = @R;", ("@R", unstarted)));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItemRuns WHERE RunId = @R;", ("@R", started)));
    }

    /// <summary>The reconcile read returns the item whose current claim's run is terminal, with the recorded output and error, and nothing for runs still going or older claims.</summary>
    [Fact]
    public async Task ListFinished_ReturnsOnlyTerminalRunsOfTheCurrentClaim()
    {
        var w = await SeedWorldAsync();
        var done = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-3));
        var going = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-3));
        var oldClaim = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-3));
        var links = Links();
        var doneRun = Guid.NewGuid();
        var goingRun = Guid.NewGuid();
        var oldRun = Guid.NewGuid();
        await links.ReserveAttemptAsync(done, w.TriggerId, await ClaimTimeAsync(done), doneRun, default);
        await links.ReserveAttemptAsync(going, w.TriggerId, await ClaimTimeAsync(going), goingRun, default);
        await links.ReserveAttemptAsync(oldClaim, w.TriggerId, await ClaimTimeAsync(oldClaim), oldRun, default);
        await SeedRunAsync(w, doneRun, "Failed", errorCategory: "ToolFailure", errorDetail: "ERP said no");
        await SeedRunAsync(w, goingRun, "Paused");
        await SeedRunAsync(w, oldRun, "Completed");
        // The item was re-claimed since: its link belongs to an older claim and must not show up.
        await ExecAsync("UPDATE queues.QueueItems SET StartedAt = DATEADD(SECOND, 5, StartedAt) WHERE ItemId = @I;", ("@I", oldClaim));

        var finished = (await links.ListFinishedAsync(100000, default)).Where(f => f.TenantId == w.TenantId).ToList();

        var row = Assert.Single(finished);
        Assert.Equal(done, row.ItemId);
        Assert.Equal("Failed", row.RunStatus);
        Assert.Equal("ToolFailure", row.ErrorCategory);
        Assert.Equal("ERP said no", row.ErrorDetail);
        Assert.Equal(w.TriggerId, row.TriggerId);
        Assert.Equal(w.WorkflowId, row.WorkflowId);
        Assert.Equal(doneRun, row.RunId);
        Assert.Equal(1, row.Attempt);
    }

    /// <summary>The sweep recovers a crash between claim and start and a link whose run never appeared, and never touches an item whose current claim has a run row.</summary>
    [Fact]
    public async Task Sweep_RecoversCrashes_AndNeverReclaimsAnItemWithALiveOrFinishedRun()
    {
        var w = await SeedWorldAsync();
        var old = DateTime.UtcNow.AddHours(-1);
        var noLink = await SeedClaimedItemAsync(w, old);
        var linkNoRun = await SeedClaimedItemAsync(w, old);
        var paused = await SeedClaimedItemAsync(w, old);
        var finishedUnreconciled = await SeedClaimedItemAsync(w, old);
        var olderClaimOnly = await SeedClaimedItemAsync(w, old);
        var links = Links();
        await links.ReserveAttemptAsync(linkNoRun, w.TriggerId, await ClaimTimeAsync(linkNoRun), Guid.NewGuid(), default);
        var pausedRun = Guid.NewGuid();
        await links.ReserveAttemptAsync(paused, w.TriggerId, await ClaimTimeAsync(paused), pausedRun, default);
        await SeedRunAsync(w, pausedRun, "Paused");
        var finishedRun = Guid.NewGuid();
        await links.ReserveAttemptAsync(finishedUnreconciled, w.TriggerId, await ClaimTimeAsync(finishedUnreconciled), finishedRun, default);
        await SeedRunAsync(w, finishedRun, "Completed");
        var olderRun = Guid.NewGuid();
        await links.ReserveAttemptAsync(olderClaimOnly, w.TriggerId, await ClaimTimeAsync(olderClaimOnly), olderRun, default);
        await SeedRunAsync(w, olderRun, "Failed");
        await ExecAsync("UPDATE queues.QueueItems SET StartedAt = DATEADD(SECOND, 1, StartedAt) WHERE ItemId = @I;", ("@I", olderClaimOnly));

        await using var db = Context(w.TenantId);
        var recovered = (await new EfQueueMaintenanceService(db, TimeProvider.System).RecoverAsync(TimeSpan.FromMinutes(10)))
            .Where(r => r.TenantId == w.TenantId).Select(r => r.ItemId).ToHashSet();

        Assert.Equal(new[] { noLink, linkNoRun, olderClaimOnly }.ToHashSet(), recovered);
        Assert.Equal((byte)1, (await ItemAsync(noLink)).Status);
        Assert.Equal(1, (await ItemAsync(noLink)).Retries);
        Assert.Equal((byte)2, (await ItemAsync(paused)).Status);
        Assert.Equal((byte)2, (await ItemAsync(finishedUnreconciled)).Status);
    }

    private static QueuesDbContext Context(Guid tenantId) =>
        new(new DbContextOptionsBuilder<QueuesDbContext>().UseSqlServer(TestDatabase.ConnectionString()).UseTenantAwareModelCaching().Options, new FixedTenant(tenantId));

    private sealed class FixedTenant(Guid tenantId) : ITenantContextAccessor
    {
        public TenantId Current { get; } = new(tenantId);
    }

    private sealed class Caller : ICallerContextAccessor
    {
        public Guid CurrentUserId => QueueConsumerAccount.Id;
    }

    private sealed class AllowAll : IPermissionChecker
    {
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(true);
    }

    /// <summary>A scope that builds the REAL EfQueueConsumer per call (no DI host needed), as the consumer account.</summary>
    private sealed class RealScope : IQueueConsumerScope
    {
        public async Task<T> RunAsync<T>(Guid tenantId, Func<QueueConsumerServices, Task<T>> work, CancellationToken cancellationToken)
        {
            await using var db = Context(tenantId);
            var consumer = new EfQueueConsumer(db, new AllowAll(), new FixedTenant(tenantId), new Caller(), TimeProvider.System);
            return await work(new QueueConsumerServices(consumer, consumer));
        }
    }

    private sealed class NoTriggers : IQueueTriggerSource
    {
        public Task<IReadOnlyList<QueueTriggerInfo>> ListEnabledAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<QueueTriggerInfo>>(Array.Empty<QueueTriggerInfo>());
    }

    private sealed class NoStarts : ITriggeredRunStarter
    {
        public Task<TriggeredRunStartResult> StartAsync(TriggeredRunStart start, CancellationToken cancellationToken) => throw new InvalidOperationException("no run may be started here");
    }

    private sealed class NoTargets : IQueueTriggerTargets
    {
        public Task<QueueTarget?> FindQueueAsync(Guid tenantId, Guid queueId, CancellationToken cancellationToken = default) => Task.FromResult<QueueTarget?>(null);

        public Task<int> GetConcurrencyCeilingAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.FromResult(5);
    }

    private sealed class RecordingAudit : IQueueConsumerAudit
    {
        public List<QueueItemAuditRecord> Records { get; } = new();

        public Task RecordAsync(QueueItemAuditRecord record, CancellationToken cancellationToken)
        {
            lock (Records)
            {
                Records.Add(record);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>An engine double that answers per run and, for a run it finalises, writes the final status like the Gateway's repair writer would.</summary>
    private sealed class Engine(Func<Guid, EngineRecoveryOutcome> answer) : IRunEngineRecovery
    {
        public List<Guid> Asked { get; } = new();

        public async Task<EngineRecoveryOutcome> TryFinalizeAsync(Guid runId, Guid tenantId, string storedStatus, CancellationToken cancellationToken)
        {
            Asked.Add(runId);
            var outcome = answer(runId);
            if (outcome == EngineRecoveryOutcome.Finalized)
            {
                await ExecAsync("UPDATE execution.RunHistory SET Status = 'Failed', CompletedAt = SYSUTCDATETIME() WHERE RunId = @R AND Status NOT IN ('Completed','Failed','Cancelled');", ("@R", runId));
            }

            return outcome;
        }
    }

    private static QueueConsumerCycle RealCycle(IRunEngineRecovery engine, RecordingAudit audit)
    {
        // Large per-cycle bounds: the test database is shared and keeps rows of earlier runs, which must not crowd this test's rows out of a bounded batch.
        var options = new QueueConsumerOptions
        {
            RunCheckAfter = TimeSpan.FromMinutes(1),
            RunRecheckInterval = TimeSpan.FromMinutes(5),
            StaleClaimThreshold = TimeSpan.FromMinutes(10),
            MaxEngineChecksPerCycle = 10000,
            MaxOutcomesPerCycle = 10000,
        };
        return new QueueConsumerCycle(
            new NoTriggers(), new RealScope(), Links(), new EfQueueMaintenanceService(Context(Guid.NewGuid()), TimeProvider.System), new NoTargets(), new NoStarts(), engine, audit,
            TimeProvider.System, options, NullLogger<QueueConsumerCycle>.Instance);
    }

    /// <summary>A run that crashed (the engine says it ended, nobody recorded a status) is finalised, then its item is failed and, with retries left, goes back to New with the error and the run id.</summary>
    [Fact]
    public async Task Cycle_RecoversACrashedRun_AndRetriesTheItem()
    {
        var w = await SeedWorldAsync(maxRetries: 3);
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-30));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await SeedRunAsync(w, runId, "Running");
        await ExecAsync("UPDATE queues.QueueItemRuns SET StartedAt = DATEADD(MINUTE, -20, SYSUTCDATETIME()) WHERE RunId = @R;", ("@R", runId));
        var audit = new RecordingAudit();
        var engine = new Engine(id => id == runId ? EngineRecoveryOutcome.Finalized : EngineRecoveryOutcome.StillActive);
        var cycle = RealCycle(engine, audit);

        await cycle.RunCycleAsync(default);   // asks the engine, which finalises the run
        await cycle.RunCycleAsync(default);   // the outcome step sees the final status and fails the item

        var item = await ItemAsync(itemId);
        Assert.Equal((byte)1, item.Status);
        Assert.Equal(1, item.Retries);
        Assert.Contains(runId.ToString(), item.Error, StringComparison.Ordinal);
        Assert.Contains(audit.Records, a => a.Event == QueueItemEvent.Failed && a.ItemId == itemId && a.WillRetry == true && a.RunId == runId);
    }

    /// <summary>A run paused on an approval is alive: the engine is asked once per re-check interval, nothing is recovered, and the item stays InProgress however old its claim is.</summary>
    [Fact]
    public async Task Cycle_LeavesAPausedRunAlone_AndDoesNotAskTheEngineEveryCycle()
    {
        var w = await SeedWorldAsync();
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddHours(-5));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await SeedRunAsync(w, runId, "Paused");
        await ExecAsync("UPDATE queues.QueueItemRuns SET StartedAt = DATEADD(HOUR, -5, SYSUTCDATETIME()) WHERE RunId = @R;", ("@R", runId));
        var engine = new Engine(_ => EngineRecoveryOutcome.StillActive);
        var cycle = RealCycle(engine, new RecordingAudit());

        await cycle.RunCycleAsync(default);
        await cycle.RunCycleAsync(default);
        await cycle.RunCycleAsync(default);

        Assert.Equal(1, engine.Asked.Count(id => id == runId));
        Assert.Equal((byte)2, (await ItemAsync(itemId)).Status);
        Assert.Equal(0, (await ItemAsync(itemId)).Retries);
        Assert.Equal("Paused", await ScalarAsync<string>("SELECT Status FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId)));
    }

    /// <summary>A run that never reached the engine (Queued, no instance) is failed with a fixed error so its item is retried.</summary>
    [Fact]
    public async Task Cycle_FailsARunThatNeverReachedTheEngine_AndRetriesTheItem()
    {
        var w = await SeedWorldAsync(maxRetries: 3);
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-30));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await SeedRunAsync(w, runId, "Queued");
        await ExecAsync("UPDATE queues.QueueItemRuns SET StartedAt = DATEADD(MINUTE, -20, SYSUTCDATETIME()) WHERE RunId = @R;", ("@R", runId));
        var cycle = RealCycle(new Engine(_ => EngineRecoveryOutcome.NoEngineInstance), new RecordingAudit());

        await cycle.RunCycleAsync(default);
        await cycle.RunCycleAsync(default);

        Assert.Equal("Failed", await ScalarAsync<string>("SELECT Status FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId)));
        var item = await ItemAsync(itemId);
        Assert.Equal((byte)1, item.Status);
        Assert.Equal(1, item.Retries);
        Assert.Contains("never picked up", await ScalarAsync<string>("SELECT ErrorDetail FROM execution.RunOutputs WHERE RunId = @R;", ("@R", runId)), StringComparison.Ordinal);
    }

    /// <summary>The retry limit ends in Failed: after MaxRetries failing runs the item stays Failed with the last error carrying its run id, and the run link is readable.</summary>
    [Fact]
    public async Task Cycle_RetryLimit_EndsFailed_WithTheLastErrorAndRunId()
    {
        var w = await SeedWorldAsync(maxRetries: 1);
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-2));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await SeedRunAsync(w, runId, "Completed", System.Text.Json.JsonSerializer.Serialize(new { FinalNodeId = "reject", Succeeded = false, OutputSummary = "x", OutputPayloadJson = "{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"TOTAL_MISMATCH\",\"errorMessage\":\"Total mismatch\"}}" }));

        var audit = new RecordingAudit();
        await RealCycle(new Engine(_ => EngineRecoveryOutcome.StillActive), audit).RunCycleAsync(default);

        var item = await ItemAsync(itemId);
        Assert.Equal((byte)4, item.Status);
        Assert.Contains("Total mismatch", item.Error, StringComparison.Ordinal);
        Assert.Contains(runId.ToString(), item.Error, StringComparison.Ordinal);
        Assert.Contains(audit.Records, a => a.Event == QueueItemEvent.Failed && a.ItemId == itemId && a.WillRetry == false);

        await using var db = Context(w.TenantId);
        var management = new EfWorkQueueManagementService(db, new AllowAll(), new AlwaysThere(), new FixedTenant(w.TenantId), new Caller(), TimeProvider.System);
        var page = await management.ListItemsPageAsync(w.QueueId, 0, 50);
        var shown = Assert.Single(page.Items);
        Assert.Equal(runId, shown.LastRunId);
        Assert.Equal(1, shown.RunAttempts);
        Assert.Contains("Total mismatch", shown.ExceptionMessage, StringComparison.Ordinal);
    }

    /// <summary>A CANCELLED run (a rejected approval, say) at the retry limit ends the item Failed (4) with the run id in the error, and the run link stays readable.</summary>
    [Fact]
    public async Task Cycle_CancelledRun_AtTheRetryLimit_EndsFailed_WithTheRunId()
    {
        var w = await SeedWorldAsync(maxRetries: 1);
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-2));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await SeedRunAsync(w, runId, "Cancelled");

        var audit = new RecordingAudit();
        await RealCycle(new Engine(_ => EngineRecoveryOutcome.StillActive), audit).RunCycleAsync(default);

        var item = await ItemAsync(itemId);
        Assert.Equal((byte)4, item.Status);
        Assert.Contains(runId.ToString(), item.Error, StringComparison.Ordinal);
        Assert.Contains(audit.Records, r => r.Event == QueueItemEvent.Failed && r.ItemId == itemId && r.WillRetry == false);

        await using var db = Context(w.TenantId);
        var management = new EfWorkQueueManagementService(db, new AllowAll(), new AlwaysThere(), new FixedTenant(w.TenantId), new Caller(), TimeProvider.System);
        var shown = Assert.Single((await management.ListItemsPageAsync(w.QueueId, 0, 50)).Items);
        Assert.Equal(runId, shown.LastRunId);
    }

    /// <summary>A link joins a run row only when the run is of the SAME tenant and the SAME trigger: a run row with the link's run id under another tenant and trigger is never reconciled, never asked
    /// about, never failed by the undispatched repair, and does not protect the item from the stale-claim sweep.</summary>
    [Fact]
    public async Task LinkJoin_RequiresTheSameTenantAndTrigger_NeverJoinsAForeignRunRow()
    {
        var w = await SeedWorldAsync(maxRetries: 3);
        var foreign = await SeedWorldAsync(other: true);
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-30));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await ExecAsync("UPDATE queues.QueueItemRuns SET StartedAt = DATEADD(MINUTE, -20, SYSUTCDATETIME()) WHERE RunId = @R;", ("@R", runId));
        await SeedRunAsync(foreign, runId, "Completed", "{\"Succeeded\":true}");

        Assert.DoesNotContain(await Links().ListFinishedAsync(100000, default), f => f.RunId == runId);
        Assert.DoesNotContain(await Links().ListActiveRunsToCheckAsync(DateTime.UtcNow, DateTime.UtcNow, 100000, default), r => r.RunId == runId);
        Assert.False(await Links().FailUndispatchedRunAsync(runId, "Transient", "x", default));
        Assert.Equal("Completed", await ScalarAsync<string>("SELECT Status FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId)));

        await using var db = Context(w.TenantId);
        var recovered = (await new EfQueueMaintenanceService(db, TimeProvider.System).RecoverAsync(TimeSpan.FromMinutes(10))).Select(r => r.ItemId).ToHashSet();
        Assert.Contains(itemId, recovered);
    }

    private sealed class AlwaysThere : IProjectValidator
    {
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(true);
    }

    /// <summary>A finished successful run completes its item once and the reconcile read no longer returns it.</summary>
    [Fact]
    public async Task Cycle_CompletesTheItemOfASuccessfulRun_Once()
    {
        var w = await SeedWorldAsync();
        var itemId = await SeedClaimedItemAsync(w, DateTime.UtcNow.AddMinutes(-2));
        var runId = Guid.NewGuid();
        await Links().ReserveAttemptAsync(itemId, w.TriggerId, await ClaimTimeAsync(itemId), runId, default);
        await SeedRunAsync(w, runId, "Completed", "{\"FinalNodeId\":\"end\",\"Succeeded\":true}");
        var audit = new RecordingAudit();
        var cycle = RealCycle(new Engine(_ => EngineRecoveryOutcome.StillActive), audit);

        await cycle.RunCycleAsync(default);
        await cycle.RunCycleAsync(default);

        Assert.Equal((byte)3, (await ItemAsync(itemId)).Status);
        Assert.Single(audit.Records, a => a.Event == QueueItemEvent.Succeeded && a.ItemId == itemId);
        Assert.DoesNotContain(await Links().ListFinishedAsync(100000, default), f => f.ItemId == itemId);
    }
}
