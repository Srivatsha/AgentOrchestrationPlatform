// File: CycleFakeTests.cs
// The queue worker cycle (QueueConsumerCycle) against fakes for every port, so each branch of the decision logic is proven without a host:
//   one run per item with the item as input, a deterministic key per (item, attempt) and the reserved run id; the limit is the lower of the trigger's own and the tenant ceiling;
//   an invalid target (queue in another project) claims nothing; a tenant quota refusal gives the claim back WITHOUT a retry and stops that tenant for the cycle; a promoted-version
//   refusal does the same for its trigger only; an oversize payload fails the item without a run; a denied consumer stops the cycle; finished runs complete or fail their items;
//   the per-cycle bounds (QC11) really bound a cycle (starts per trigger, outcomes, engine checks); an already-started answer audits the link's reserved run id.
// The real-SQL behaviour of the same cycle is in QueueSqlIntegrationTests and in the Platform API host tests.

using System.Text.Json;

using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueueConsumer.Infrastructure;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

using Microsoft.Extensions.Configuration;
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

        public List<(Guid Item, bool AllowRetry, string? Output)> FailedDetails { get; } = new();

        public List<(Guid Item, string? Output)> CompletedOutputs { get; } = new();

        public List<Guid> DiscardedRuns { get; } = new();

        public List<(Guid Item, DateTime ClaimedAt)> ClaimTimes { get; } = new();

        public bool StaleClaim { get; set; }

        public bool RunsStayQueued { get; set; }

        public List<TriggeredRunStart> Starts { get; } = new();

        public List<QueueItemAuditRecord> Audit { get; } = new();

        public Func<TriggeredRunStart, Exception?> StartFault { get; set; } = _ => null;

        public Exception? ClaimFault { get; set; }

        public List<FinishedItemRun> Finished { get; } = new();

        public List<int> FinishedMaxima { get; } = new();

        public List<int> EngineCheckMaxima { get; } = new();

        public Func<TriggeredRunStart, TriggeredRunStartResult?> StartResult { get; set; } = _ => null;

        public QueueItemStatus StatusAfterFail { get; set; } = QueueItemStatus.New;

        public IQueueItemRunStartHook? Hook { get; set; }

        public QueueConsumerCycle Build(QueueConsumerOptions? options = null) => new(
            new Triggers_(this), new Scope_(this), new Links_(this), new Recovery_(), new Targets_(this), new Starter_(this), new Engine_(), new Audit_(this),
            TimeProvider.System, options ?? new QueueConsumerOptions(), NullLogger<QueueConsumerCycle>.Instance, null, Hook);
    }

    private sealed class Triggers_(Rig r) : IQueueTriggerSource
    {
        public Task<IReadOnlyList<QueueTriggerInfo>> ListEnabledAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<QueueTriggerInfo>>(r.Triggers.ToList());
    }

    private sealed class Scope_(Rig r) : IQueueConsumerScope
    {
        public Task<T> RunAsync<T>(Guid tenantId, Func<QueueConsumerServices, Task<T>> work, CancellationToken ct) => work(new QueueConsumerServices(new Consumer_(), new Ops_(r)));
    }

    private sealed class Consumer_ : IQueueConsumer
    {
        public Task<QueueItem?> ClaimNextAsync(Guid queueId, Guid consumerId, Guid tenantId) => throw new NotSupportedException();

        public Task CompleteAsync(Guid itemId, Guid consumerId, string? outputJson) => throw new NotSupportedException("the cycle must use the claim-tied operations");

        public Task FailAsync(Guid itemId, Guid consumerId, string exceptionMessage) => throw new NotSupportedException("the cycle must use the claim-tied operations");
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

        public Task ReleaseClaimAsync(Guid itemId, Guid consumerId) => throw new NotSupportedException("the cycle must use the claim-tied overload");

        public Task<bool> ReleaseClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc)
        {
            r.ClaimTimes.Add((itemId, claimedAtUtc));
            if (r.StaleClaim)
            {
                return Task.FromResult(false);
            }

            r.Released.Add((itemId, consumerId));
            return Task.FromResult(true);
        }

        public Task<bool> CompleteClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string? outputJson)
        {
            r.ClaimTimes.Add((itemId, claimedAtUtc));
            if (r.StaleClaim)
            {
                return Task.FromResult(false);
            }

            r.Completed.Add((itemId, consumerId));
            r.CompletedOutputs.Add((itemId, outputJson));
            return Task.FromResult(true);
        }

        public Task<bool> FailClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string exceptionMessage)
        {
            r.ClaimTimes.Add((itemId, claimedAtUtc));
            if (r.StaleClaim)
            {
                return Task.FromResult(false);
            }

            r.Failed.Add((itemId, consumerId, exceptionMessage));
            return Task.FromResult(true);
        }

        public Task<bool> FailClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string exceptionMessage, bool allowRetry, string? outputJson)
        {
            r.FailedDetails.Add((itemId, allowRetry, outputJson));
            return FailClaimAsync(itemId, consumerId, claimedAtUtc, exceptionMessage);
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

        public Task<IReadOnlyList<FinishedItemRun>> ListFinishedAsync(int max, CancellationToken ct)
        {
            r.FinishedMaxima.Add(max);
            return Task.FromResult<IReadOnlyList<FinishedItemRun>>(r.Finished.Take(max).ToList());
        }

        public Task<IReadOnlyList<ActiveItemRun>> ListActiveRunsToCheckAsync(DateTime a, DateTime b, int max, CancellationToken ct)
        {
            r.EngineCheckMaxima.Add(max);
            return Task.FromResult<IReadOnlyList<ActiveItemRun>>(Array.Empty<ActiveItemRun>());
        }

        public Task MarkCheckedAsync(Guid runId, DateTime at, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> IsRunStillQueuedAsync(Guid runId, CancellationToken ct) => Task.FromResult(r.RunsStayQueued);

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
            return fault is null ? Task.FromResult(r.StartResult(start) ?? new TriggeredRunStartResult(start.ReservedRunId ?? Guid.NewGuid(), false)) : throw fault;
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

    private sealed class RecordingHook : IQueueItemRunStartHook
    {
        public List<QueueItemRunContext> Contexts { get; } = new();

        public IRunPreDispatchContributor? ForItem(QueueItemRunContext context)
        {
            Contexts.Add(context);
            return new NoopContributor();
        }
    }

    private sealed class NoopContributor : IRunPreDispatchContributor
    {
        public Task BeforeDispatchAsync(RunPreDispatchContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>The start hook is asked once per started item with ids only (tenant, queue's project, queue, item, trigger, workflow, attempt) and its contributor travels on the start (QC26).</summary>
    [Fact]
    public async Task StartHook_IsAskedPerItem_AndItsContributorTravelsOnTheStart()
    {
        var project = Guid.NewGuid();
        var (rig, trigger, queueId) = OneTrigger(2, 2, projectId: project);
        var hook = new RecordingHook();
        rig.Hook = hook;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, hook.Contexts.Count);
        Assert.All(hook.Contexts, c => Assert.Equal((trigger.TenantId, (Guid?)project, queueId, trigger.TriggerId, trigger.WorkflowId), (c.TenantId, c.ProjectId, c.QueueId, c.TriggerId, c.WorkflowId)));
        Assert.Equal(2, hook.Contexts.Select(c => c.ItemId).Distinct().Count());
        Assert.Equal(2, rig.Starts.Count);
        Assert.All(rig.Starts, s => Assert.IsType<NoopContributor>(s.PreDispatch));
    }

    /// <summary>With no hook registered the start carries no contributor (every non-email deployment behaves as before).</summary>
    [Fact]
    public async Task NoHook_StartsCarryNoContributor()
    {
        var (rig, _, _) = OneTrigger(1, 1);

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Null(Assert.Single(rig.Starts).PreDispatch);
    }

    /// <summary>A pre-dispatch REFUSAL (the grant could not stand) fails the item with the fixed message and audits Failed with the reason code; the cycle goes on with the next item (QC28).</summary>
    [Fact]
    public async Task PreDispatchRefusal_FailsTheItemWithTheReasonCode_AndAuditsIt()
    {
        var (rig, _, _) = OneTrigger(2, 2);
        var first = true;
        rig.StartFault = _ =>
        {
            var refuse = first;
            first = false;
            return refuse ? new RunPreDispatchRefusedException("ATTACHMENT_GRANT_REFUSED") : null;
        };

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, rig.Starts.Count);
        var failed = Assert.Single(rig.Failed);
        Assert.Contains("ATTACHMENT_GRANT_REFUSED", failed.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Released);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Failed && a.ReasonCode == "ATTACHMENT_GRANT_REFUSED" && a.RunId is null);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.RunStarted);
    }

    /// <summary>A pre-dispatch DEFERRAL (the required audit write failed) releases the claim without a retry, audits the deferral with the code and stops that trigger for the cycle (QC31).</summary>
    [Fact]
    public async Task PreDispatchDeferral_ReleasesWithoutRetry_AndStopsTheTrigger()
    {
        var (rig, _, _) = OneTrigger(3, 2);
        rig.StartFault = _ => new RunPreDispatchDeferredException("AUDIT_UNAVAILABLE");

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Single(rig.Starts);
        Assert.Single(rig.Released);
        Assert.Empty(rig.Failed);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Deferred && a.ReasonCode == "AUDIT_UNAVAILABLE");
    }

    /// <summary>NB1: a refusal's fail, a deferral's release and an outcome's complete/fail each pass the CLAIM TIME of the item (its StartedAt, the link's ClaimedAt), never a bare consumer id.</summary>
    [Fact]
    public async Task EveryItemWrite_CarriesTheClaimTime()
    {
        var (rig, _, queueId) = OneTrigger(2, 2);
        var items = rig.Items[queueId].ToArray();
        var first = true;
        rig.StartFault = _ =>
        {
            var refuse = first;
            first = false;
            return refuse ? new RunPreDispatchRefusedException("X") : new RunQuotaExceededException("t");
        };
        var finished = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":true}", null, null, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        rig.Finished.Add(finished);

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Contains(rig.ClaimTimes, c => c.Item == items[0].ItemId && c.ClaimedAt == items[0].StartedAt.UtcDateTime);
        Assert.Contains(rig.ClaimTimes, c => c.Item == items[1].ItemId && c.ClaimedAt == items[1].StartedAt.UtcDateTime);
        Assert.Contains(rig.ClaimTimes, c => c.Item == finished.ItemId && c.ClaimedAt == finished.ClaimedAtUtc);
    }

    /// <summary>NB1: a stale claim (the item moved on) is a logged no-op: no exception breaks the cycle, nothing is audited as written, and the next item is still served.</summary>
    [Fact]
    public async Task StaleClaim_IsANoOp_NotAnException()
    {
        var (rig, _, _) = OneTrigger(2, 2);
        rig.StartFault = _ => new RunQuotaExceededException("t");
        rig.StaleClaim = true;
        rig.Finished.Add(new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":true}", null, null, DateTime.UtcNow));

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.Completed);
        Assert.Empty(rig.Released);
        Assert.DoesNotContain(rig.Audit, a => a.Event is QueueItemEvent.Succeeded or QueueItemEvent.Deferred or QueueItemEvent.Failed);
    }

    /// <summary>NB2: when the start path's cancel did not take and the run is still Queued, a refusal leaves the claim and link alone (nothing failed, released or discarded) so the engine check fails the run later.</summary>
    [Fact]
    public async Task PreDispatchRefusal_WithRunStillQueued_LeavesTheClaimAndLink()
    {
        var (rig, _, _) = OneTrigger(2, 2);
        rig.StartFault = _ => new RunPreDispatchRefusedException("ATTACHMENT_GRANT_REFUSED");
        rig.RunsStayQueued = true;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.Failed);
        Assert.Empty(rig.Released);
        Assert.Empty(rig.DiscardedRuns);
        Assert.DoesNotContain(rig.Audit, a => a.Event is QueueItemEvent.Failed or QueueItemEvent.Deferred);
    }

    /// <summary>NB2: the same for a deferral: a still-Queued run keeps the claim and link in place.</summary>
    [Fact]
    public async Task PreDispatchDeferral_WithRunStillQueued_LeavesTheClaimAndLink()
    {
        var (rig, _, _) = OneTrigger(2, 2);
        rig.StartFault = _ => new RunPreDispatchDeferredException("AUDIT_UNAVAILABLE");
        rig.RunsStayQueued = true;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Empty(rig.Released);
        Assert.Empty(rig.DiscardedRuns);
        Assert.DoesNotContain(rig.Audit, a => a.Event == QueueItemEvent.Deferred);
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
        var ok = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":true}", null, null, DateTime.UtcNow);
        var bad = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":false,\"OutputSummary\":\"nope\"}", null, null, DateTime.UtcNow);
        var cancelled = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Cancelled", null, null, null, DateTime.UtcNow);
        rig.Finished.AddRange(new[] { ok, bad, cancelled });
        rig.StatusAfterFail = QueueItemStatus.Failed;

        await rig.Build().RunCycleAsync(CancellationToken.None);

        Assert.Equal((ok.ItemId, trigger), Assert.Single(rig.Completed));
        Assert.Equal(2, rig.Failed.Count);
        Assert.Equal(new[] { bad.ItemId, cancelled.ItemId }.OrderBy(x => x), rig.Failed.Select(f => f.Item).OrderBy(x => x));
        Assert.DoesNotContain(rig.Failed, f => f.Item == ok.ItemId);
        Assert.All(rig.Failed, f => Assert.Equal(trigger, f.Consumer));
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Succeeded && a.RunId == ok.RunId);
        Assert.Contains(rig.Audit, a => a.Event == QueueItemEvent.Failed && a.RunId == bad.RunId && a.WillRetry == false);
    }

    /// <summary>QC11: MaxStartsPerTriggerPerCycle bounds one cycle (five waiting items, a bound of two: two starts, the rest wait for the next cycle).</summary>
    [Fact]
    public async Task PerCycleBound_Starts_StopsATriggerAtTheBound()
    {
        var (rig, _, queueId) = OneTrigger(5, 5);
        var cycle = rig.Build(new QueueConsumerOptions { MaxStartsPerTriggerPerCycle = 2 });

        await cycle.RunCycleAsync(CancellationToken.None);
        Assert.Equal(2, rig.Starts.Count);
        Assert.Equal(3, rig.Items[queueId].Count);

        await cycle.RunCycleAsync(CancellationToken.None);
        Assert.Equal(4, rig.Starts.Count);
        Assert.Single(rig.Items[queueId]);
    }

    /// <summary>QC11: MaxOutcomesPerCycle is passed to the reader and bounds the outcomes written in one cycle; the engine-check bound is passed too.</summary>
    [Fact]
    public async Task PerCycleBound_OutcomesAndEngineChecks_AreAppliedToTheReaders()
    {
        var rig = new Rig();
        var trigger = Guid.NewGuid();
        for (var i = 0; i < 5; i++)
        {
            rig.Finished.Add(new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, trigger, Guid.NewGuid(), 1, Guid.NewGuid(), "Completed", "{\"Succeeded\":true}", null, null, DateTime.UtcNow));
        }

        await rig.Build(new QueueConsumerOptions { MaxOutcomesPerCycle = 2, MaxEngineChecksPerCycle = 3 }).RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, rig.Completed.Count);
        Assert.Equal(new[] { 2 }, rig.FinishedMaxima);
        Assert.Equal(new[] { 3 }, rig.EngineCheckMaxima);
    }

    /// <summary>The start seam answers "already started" with another run id than the one reserved: the audit row names the LINK's reserved run id, never the seam's.</summary>
    [Fact]
    public async Task AlreadyStarted_AuditsTheLinksReservedRunId()
    {
        var (rig, _, _) = OneTrigger(1, 1);
        var earlier = Guid.NewGuid();
        rig.StartResult = _ => new TriggeredRunStartResult(earlier, true);

        await rig.Build().RunCycleAsync(CancellationToken.None);

        var started = Assert.Single(rig.Audit, a => a.Event == QueueItemEvent.RunStarted);
        Assert.Equal(rig.Starts[0].ReservedRunId, started.RunId);
        Assert.NotEqual(earlier, started.RunId);
    }

    /// <summary>The options are validated at startup: a zero payload size, one above the run-input limit, a stale threshold under two minutes and a zero per-cycle maximum are each refused; the defaults are valid.</summary>
    [Theory]
    [InlineData("MaxPayloadBytes", 0)]
    [InlineData("MaxPayloadBytes", QueueConsumerOptions.MaxPayloadBytesCeiling + 1)]
    [InlineData("StaleClaimThreshold", 119)]
    [InlineData("MaxStartsPerTriggerPerCycle", 0)]
    [InlineData("MaxOutcomesPerCycle", 0)]
    [InlineData("MaxEngineChecksPerCycle", -1)]
    public void Options_AreValidated(string property, int value)
    {
        Assert.Empty(new QueueConsumerOptions().Validate());
        var options = new QueueConsumerOptions();
        if (property == "StaleClaimThreshold")
        {
            options.StaleClaimThreshold = TimeSpan.FromSeconds(value);
        }
        else
        {
            typeof(QueueConsumerOptions).GetProperty(property)!.SetValue(options, value);
        }

        Assert.NotEmpty(options.Validate());
    }

    /// <summary>The boundary values are accepted.</summary>
    [Fact]
    public void Options_BoundaryValuesAreAccepted()
    {
        Assert.Empty(new QueueConsumerOptions { MaxPayloadBytes = 1, StaleClaimThreshold = TimeSpan.FromMinutes(2), MaxStartsPerTriggerPerCycle = 1, MaxOutcomesPerCycle = 1, MaxEngineChecksPerCycle = 1 }.Validate());
        Assert.Empty(new QueueConsumerOptions { MaxPayloadBytes = QueueConsumerOptions.MaxPayloadBytesCeiling }.Validate());
    }

    /// <summary>Registering the consumer with an invalid configured value fails at startup (not at the first cycle), naming the problem; a valid configuration registers.</summary>
    [Fact]
    public void AddQueueConsumer_RefusesInvalidOptionsAtStartup()
    {
        static Microsoft.Extensions.Configuration.IConfiguration Config(string key, string value) => new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Gateway"] = "Server=.;Database=x;Integrated Security=true",
                [$"BackgroundServices:QueueConsumer:{key}"] = value,
            }).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddQueueConsumer(Config("StaleClaimThreshold", "00:00:30")));
        Assert.Contains("StaleClaimThreshold", ex.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddQueueConsumer(Config("MaxStartsPerTriggerPerCycle", "0")));
        Assert.Throws<InvalidOperationException>(() => new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddQueueConsumer(Config("MaxPayloadBytes", "99999999")));
        new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddQueueConsumer(Config("MaxPayloadBytes", "1000"));
    }
}
