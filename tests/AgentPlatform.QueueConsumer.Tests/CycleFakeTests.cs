// File: CycleFakeTests.cs
// The queue worker cycle (QueueConsumerCycle) against fakes for every port, so each branch of the decision logic is proven without a host:
//   one run per item with the item as input, a deterministic key per (item, attempt) and the reserved run id; the limit is the lower of the trigger's own and the tenant ceiling;
//   an invalid target (queue in another project) claims nothing; a tenant quota refusal gives the claim back WITHOUT a retry and stops that tenant for the cycle; a promoted-version
//   refusal does the same for its trigger only; an oversize payload fails the item without a run; a denied consumer stops the cycle; finished runs complete or fail their items.
// The real-SQL behaviour of the same cycle is in QueueSqlIntegrationTests and in the Platform API host tests.

using System.Text.Json;

using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.QueueConsumer.Tests;

/// <summary>Decision-logic tests of the worker cycle over fakes.</summary>
public sealed class CycleFakeTests
{
    private sealed class Rig
    {
        public List<QueueTriggerInfo> Triggers { get; } = new();

        public Dictionary<Guid, Queue<QueueItem>> Items { get; } = new();

        public Dictionary<Guid, QueueTarget> Queues { get; } = new();

        public int Ceiling { get; set; } = 5;

        public List<int> ClaimLimits { get; } = new();

        public List<(Guid Item, Guid Consumer)> Released { get; } = new();

        public List<(Guid Item, Guid Consumer, string Message)> Failed { get; } = new();

        public List<(Guid Item, Guid Consumer)> Completed { get; } = new();

        public List<Guid> DiscardedRuns { get; } = new();

        public List<TriggeredRunStart> Starts { get; } = new();

        public List<QueueItemAuditRecord> Audit { get; } = new();

        public Func<TriggeredRunStart, Exception?> StartFault { get; set; } = _ => null;

        public Exception? ClaimFault { get; set; }

        public List<FinishedItemRun> Finished { get; } = new();

        public QueueItemStatus StatusAfterFail { get; set; } = QueueItemStatus.New;

        public QueueConsumerCycle Build(QueueConsumerOptions? options = null) => new(
            new Triggers_(this), new Scope_(this), new Links_(this), new Recovery_(), new Targets_(this), new Starter_(this), new Engine_(), new Audit_(this),
            TimeProvider.System, options ?? new QueueConsumerOptions(), NullLogger<QueueConsumerCycle>.Instance);
    }

    private sealed class Triggers_(Rig r) : IQueueTriggerSource
    {
        public Task<IReadOnlyList<QueueTriggerInfo>> ListEnabledAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<QueueTriggerInfo>>(r.Triggers.ToList());
    }

    private sealed class Scope_(Rig r) : IQueueConsumerScope
    {
        public Task<T> RunAsync<T>(Guid tenantId, Func<QueueConsumerServices, Task<T>> work, CancellationToken ct) => work(new QueueConsumerServices(new Consumer_(r), new Ops_(r)));
    }

    private sealed class Consumer_(Rig r) : IQueueConsumer
    {
        public Task<QueueItem?> ClaimNextAsync(Guid queueId, Guid consumerId, Guid tenantId) => throw new NotSupportedException();

        public Task CompleteAsync(Guid itemId, Guid consumerId, string? outputJson)
        {
            r.Completed.Add((itemId, consumerId));
            return Task.CompletedTask;
        }

        public Task FailAsync(Guid itemId, Guid consumerId, string exceptionMessage)
        {
            r.Failed.Add((itemId, consumerId, exceptionMessage));
            return Task.CompletedTask;
        }
    }

    private sealed class Ops_(Rig r) : IQueueConsumerOperations
    {
        public Task<QueueItem?> ClaimNextWithinLimitAsync(Guid queueId, Guid consumerId, Guid tenantId, int maxInProgress)
        {
            if (r.ClaimFault is not null)
            {
                throw r.ClaimFault;
            }

            r.ClaimLimits.Add(maxInProgress);
            return Task.FromResult(r.Items.TryGetValue(queueId, out var q) && q.Count > 0 ? q.Dequeue() : null);
        }

        public Task ReleaseClaimAsync(Guid itemId, Guid consumerId)
        {
            r.Released.Add((itemId, consumerId));
            return Task.CompletedTask;
        }

        public Task<QueueItemStatus?> GetItemStatusAsync(Guid itemId) => Task.FromResult<QueueItemStatus?>(r.StatusAfterFail);
    }

    private sealed class Links_(Rig r) : IQueueRunLinkStore
    {
        private int _attempt;

        public Task<int> ReserveAttemptAsync(Guid itemId, Guid triggerId, DateTime claimedAtUtc, Guid runId, CancellationToken ct) => Task.FromResult(++_attempt);

        public Task DiscardUnstartedAsync(Guid runId, CancellationToken ct)
        {
            r.DiscardedRuns.Add(runId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<FinishedItemRun>> ListFinishedAsync(int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<FinishedItemRun>>(r.Finished.ToList());

        public Task<IReadOnlyList<ActiveItemRun>> ListActiveRunsToCheckAsync(DateTime a, DateTime b, int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<ActiveItemRun>>(Array.Empty<ActiveItemRun>());

        public Task MarkCheckedAsync(Guid runId, DateTime at, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> FailUndispatchedRunAsync(Guid runId, string c, string d, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class Recovery_ : IQueueStaleClaimRecovery
    {
        public Task<IReadOnlyList<RecoveredQueueItem>> RecoverAsync(TimeSpan staleThreshold) => Task.FromResult<IReadOnlyList<RecoveredQueueItem>>(Array.Empty<RecoveredQueueItem>());
    }

    private sealed class Targets_(Rig r) : IQueueTriggerTargets
    {
        public Task<QueueTarget?> FindQueueAsync(Guid tenantId, Guid queueId, CancellationToken ct) => Task.FromResult(r.Queues.TryGetValue(queueId, out var q) ? q : null);

        public Task<int> GetConcurrencyCeilingAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(r.Ceiling);
    }

    private sealed class Starter_(Rig r) : ITriggeredRunStarter
    {
        public Task<TriggeredRunStartResult> StartAsync(TriggeredRunStart start, CancellationToken ct)
        {
            r.Starts.Add(start);
            var fault = r.StartFault(start);
            return fault is null ? Task.FromResult(new TriggeredRunStartResult(start.ReservedRunId ?? Guid.NewGuid(), false)) : throw fault;
        }
    }

    private sealed class Engine_ : IRunEngineRecovery
    {
        public Task<EngineRecoveryOutcome> TryFinalizeAsync(Guid runId, Guid tenantId, string storedStatus, CancellationToken ct) => Task.FromResult(EngineRecoveryOutcome.StillActive);
    }

    private sealed class Audit_(Rig r) : IQueueConsumerAudit
    {
        public Task RecordAsync(QueueItemAuditRecord record, CancellationToken ct)
        {
            r.Audit.Add(record);
            return Task.CompletedTask;
        }
    }

    private static (Rig Rig, QueueTriggerInfo Trigger, Guid QueueId) OneTrigger(int itemCount, int maxConcurrency = 2, Guid? tenantId = null, Guid? projectId = null, Rig? rig = null)
    {
        rig ??= new Rig();
        var queueId = Guid.NewGuid();
        var tenant = tenantId ?? Guid.NewGuid();
        var trigger = new QueueTriggerInfo(Guid.NewGuid(), Guid.NewGuid(), tenant, projectId, new QueueTriggerConfig(queueId, maxConcurrency).ToJson());
        rig.Triggers.Add(trigger);
        rig.Queues[queueId] = new QueueTarget(queueId, projectId);
        rig.Items[queueId] = new Queue<QueueItem>(Enumerable.Range(0, itemCount).Select(i =>
            new QueueItem(Guid.NewGuid(), queueId, 0, "{\"n\":" + i + "}", $"ref-{i}", 0, trigger.TriggerId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null)));
        return (rig, trigger, queueId);
    }

    /// <summary>One run per claimed item, with the item as input, the reserved run id and a deterministic key per (item, attempt), started as the queue-consumer account.</summary>
    [Fact]
    public async Task StartsOneRunPerItem_WithTheItemAsInput_ReservedRunId_AndDeterministicKey()
    {
        var (rig, trigger, queueId) = OneTrigger(2);
        var items = rig.Items[queueId].ToArray();

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, rig.Starts.Count);
        for (var i = 0; i < 2; i++)
        {
            var start = rig.Starts[i];
            Assert.Equal(trigger.TenantId, start.TenantId);
            Assert.Equal(trigger.WorkflowId, start.WorkflowId);
            Assert.Equal(trigger.TriggerId, start.TriggerId);
            Assert.Equal($"queue-item-{items[i].ItemId:N}-{i + 1}", start.IdempotencyKey);
            Assert.Equal(QueueConsumerAccount.Id, start.Actor.ServiceAccountId);
            Assert.Equal("queue-consumer", start.Actor.ClientId);
            Assert.NotNull(start.ReservedRunId);
            using var doc = JsonDocument.Parse(start.InputPayloadJson);
            Assert.Equal(items[i].ItemId.ToString(), doc.RootElement.GetProperty("item").GetProperty("id").GetString());
            Assert.Equal(i, doc.RootElement.GetProperty("payload").GetProperty("n").GetInt32());
        }

        Assert.Equal(2, rig.Audit.Count(a => a.Event == QueueItemEvent.RunStarted));
    }

    /// <summary>The claim limit is the lower of the trigger's own limit and the tenant's current ceiling.</summary>
    [Theory]
    [InlineData(10, 3, 3)]
    [InlineData(2, 5, 2)]
    public async Task ClaimLimit_IsTheLowerOfTheTriggerLimitAndTheTenantCeiling(int triggerLimit, int ceiling, int expected)
    {
        var (rig, _, _) = OneTrigger(1, triggerLimit);
        rig.Ceiling = ceiling;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.All(rig.ClaimLimits, l => Assert.Equal(expected, l));
    }

    /// <summary>A queue that is in another project than the workflow is not claimed from; a deferral is audited.</summary>
    [Fact]
    public async Task TargetInAnotherProject_ClaimsNothing()
    {
        var (rig, trigger, queueId) = OneTrigger(1, 1, projectId: Guid.NewGuid());
        rig.Queues[queueId] = new QueueTarget(queueId, Guid.NewGuid());

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.ClaimLimits);
        Assert.Empty(rig.Starts);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Deferred && a.ReasonCode == "TARGET_INVALID" && a.TriggerId == trigger.TriggerId);
    }

    /// <summary>A queue that no longer exists in the tenant is not claimed from.</summary>
    [Fact]
    public async Task MissingQueue_ClaimsNothing()
    {
        var (rig, _, queueId) = OneTrigger(1);
        rig.Queues.Remove(queueId);

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.ClaimLimits);
    }

    /// <summary>A tenant quota refusal gives the claim back without consuming a retry, drops the link, audits it and stops that tenant for the cycle.</summary>
    [Fact]
    public async Task QuotaRefusal_ReleasesWithoutRetry_AndStopsTheTenantForTheCycle()
    {
        var tenant = Guid.NewGuid();
        var (rig, first, _) = OneTrigger(3, 2, tenant);
        var (_, second, _) = OneTrigger(3, 2, tenant, rig: rig);
        rig.StartFault = _ => new RunQuotaExceededException(tenant.ToString());

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Single(rig.Starts);
        Assert.Single(rig.Released);
        Assert.Equal(first.TriggerId, rig.Released[0].Consumer);
        Assert.Empty(rig.Failed);
        Assert.Single(rig.DiscardedRuns);
        Assert.Equal(rig.Starts[0].ReservedRunId, rig.DiscardedRuns[0]);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Deferred && a.ReasonCode == "QUOTA_EXCEEDED");
        Assert.DoesNotContain(rig.Starts, s => s.TriggerId == second.TriggerId);
    }

    /// <summary>A promoted-version refusal gives the claim back without a retry and stops THIS trigger, while another tenant's trigger is still served.</summary>
    [Fact]
    public async Task NotPromoted_ReleasesWithoutRetry_StopsThatTrigger_NotOtherTenants()
    {
        var (rig, unpromoted, _) = OneTrigger(2, 2);
        var (_, other, _) = OneTrigger(1, 1, rig: rig);
        rig.StartFault = s => s.TriggerId == unpromoted.TriggerId ? new WorkflowNotPromotedException(s.WorkflowId.ToString(), "Dev") : null;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, rig.Starts.Count);
        Assert.Single(rig.Released);
        Assert.Empty(rig.Failed);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Deferred && a.ReasonCode == "NOT_PROMOTED");
        Assert.Contains(rig.Starts, s => s.TriggerId == other.TriggerId);
    }

    /// <summary>An oversize payload fails the item with a fixed message and no run is started.</summary>
    [Fact]
    public async Task OversizePayload_FailsTheItem_AndStartsNoRun()
    {
        var (rig, _, queueId) = OneTrigger(0, 1);
        rig.Items[queueId].Enqueue(new QueueItem(Guid.NewGuid(), queueId, 0, new string('x', 5000), null, 0, Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null));

        await rig.Build(new QueueConsumerOptions { MaxPayloadBytes = 1000 }).RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.Starts);
        Assert.Single(rig.Failed);
        Assert.Contains("larger than the limit", rig.Failed[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain("xxxx", rig.Failed[0].Message, StringComparison.Ordinal);
    }

    /// <summary>A consumer that is not allowed to consume claims nothing for any trigger and the denial is audited.</summary>
    [Fact]
    public async Task DeniedConsumer_StopsTheWholeCycle()
    {
        var (rig, _, _) = OneTrigger(1);
        OneTrigger(1, rig: rig);
        rig.ClaimFault = new QueueAuthorizationException(Guid.NewGuid(), QueueConsumerAccount.Id);

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.Starts);
        Assert.Single(rig.Audit, a => a.ReasonCode == "CONSUMER_DENIED");
    }

    /// <summary>Finished runs complete or fail their items with the trigger as the consumer id; a failed item that went back to New is audited as a retry.</summary>
    [Fact]
    public async Task FinishedRuns_CompleteOrFailTheirItems()
    {
        var rig = new Rig();
        var trigger = Guid.NewGuid();
        var ok = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":true}", null, null);
        var bad = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":false,\"OutputSummary\":\"nope\"}", null, null);
        var cancelled = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Cancelled", null, null, null);
        rig.Finished.AddRange(new[] { ok, bad, cancelled });
        rig.StatusAfterFail = QueueItemStatus.Failed;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Equal((ok.ItemId, trigger), Assert.Single(rig.Completed));
        Assert.Equal(2, rig.Failed.Count);
        Assert.All(rig.Failed, f => Assert.Equal(trigger, f.Consumer));
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Succeeded && a.RunId == ok.RunId);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Failed && a.RunId == bad.RunId && a.WillRetry == false);
    }
}
