// File: QueueConsumerPorts.cs
// The ports and plain data of the queue consumer (build-queue-consumer), all in one place so the worker cycle reads against abstractions only (DIP):
//   QueueConsumerAccount       the fixed identity the consumer acts as (service account "queue-consumer", migration 0060). Never a persona.
//   IQueueTriggerSource        the enabled, not-deleted Queue triggers of every tenant, with the tenant and project of each one's WORKFLOW (derived server-side).
//   IQueueConsumerScope        runs queue operations as the consumer inside one tenant's scope (ambient tenant, fresh DI scope, ambient caller = the service account).
//   IRunEngineRecovery         asks the orchestration engine about a run that has been active for a long time and records a final status the Runner never could.
//   IQueueConsumerAudit        writes the audit rows of item events (the host implements it over IAuditWriter).
//   IQueueRunFactsReader / IQueueItemHistoryStore  (build-queue-dispatch) the run facts and the AttemptsData writer behind the item attempts history.
//   IQueueItemRunStartHook     optional: gives the start of one item's run a pre-dispatch contributor (the host's email attachment grant, threat note QC26 to QC31).
// Nothing here knows ASP.NET, SQL or the audit component.

namespace AgentPlatform.QueueConsumer.Application;

using AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>The identity the queue consumer acts as.</summary>
public static class QueueConsumerAccount
{
    /// <summary>The seeded service account id (migration 0060).</summary>
    public static readonly Guid Id = new("3F0A7C10-0000-4000-8000-000000000003");

    /// <summary>The seeded client id of the account.</summary>
    public const string ClientId = "queue-consumer";
}

/// <summary>An enabled Queue trigger with the tenant and project of its workflow.</summary>
/// <param name="TriggerId">The trigger (also the consumer id stamped on claimed items).</param>
/// <param name="WorkflowId">The workflow each item runs.</param>
/// <param name="TenantId">The workflow's tenant (never taken from the trigger configuration).</param>
/// <param name="ProjectId">The workflow's project, if any.</param>
/// <param name="ConfigJson">The trigger's stored configuration ({"queueId","maxConcurrency"}).</param>
public sealed record QueueTriggerInfo(Guid TriggerId, Guid WorkflowId, Guid TenantId, Guid? ProjectId, string ConfigJson);

/// <summary>Reads the Queue triggers the worker must serve this cycle.</summary>
public interface IQueueTriggerSource
{
    /// <summary>Lists every enabled, not deleted Queue trigger of a live workflow, across all tenants.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The triggers.</returns>
    Task<IReadOnlyList<QueueTriggerInfo>> ListEnabledAsync(CancellationToken cancellationToken);
}

/// <summary>The tenant-scoped queue services the consumer acts through.</summary>
/// <param name="Consumer">The fixed claim, complete and fail contract.</param>
/// <param name="Operations">Claim within a limit, release and status.</param>
public sealed record QueueConsumerServices(IQueueConsumer Consumer, IQueueConsumerOperations Operations);

/// <summary>Runs work as the queue consumer inside one tenant.</summary>
public interface IQueueConsumerScope
{
    /// <summary>Runs <paramref name="work"/> with the tenant made ambient, a fresh DI scope and the consumer service account as the ambient caller.</summary>
    /// <typeparam name="T">The work's result.</typeparam>
    /// <param name="tenantId">The tenant, derived server-side by the caller (the trigger's workflow, or the item's queue).</param>
    /// <param name="work">The work, given the scope's queue services.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The work's result.</returns>
    Task<T> RunAsync<T>(Guid tenantId, Func<QueueConsumerServices, Task<T>> work, CancellationToken cancellationToken);
}

/// <summary>What asking the engine about a long-active run led to.</summary>
public enum EngineRecoveryOutcome
{
    /// <summary>The engine says the run is still going (running, paused on an approval, retrying): leave it alone.</summary>
    StillActive,

    /// <summary>The engine says the run ended and a final status was recorded for it.</summary>
    Finalized,

    /// <summary>The engine has no instance for the run.</summary>
    NoEngineInstance,
}

/// <summary>Finalises runs the Runner never recorded an end for.</summary>
public interface IRunEngineRecovery
{
    /// <summary>Asks the engine about a run and records a final status when it ended.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="storedStatus">The status execution.RunHistory shows.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What happened.</returns>
    Task<EngineRecoveryOutcome> TryFinalizeAsync(Guid runId, Guid tenantId, string storedStatus, CancellationToken cancellationToken);
}

/// <summary>What the start hook is told about the item whose run is about to start. Ids only.</summary>
/// <param name="TenantId">The queue's tenant (the trigger's workflow tenant, never the item's Reference).</param>
/// <param name="ProjectId">The queue's project, which the cycle already proved equal to the workflow's project; null when the workflow has none.</param>
/// <param name="QueueId">The queue.</param>
/// <param name="ItemId">The claimed item.</param>
/// <param name="TriggerId">The Queue trigger.</param>
/// <param name="WorkflowId">The trigger's workflow.</param>
/// <param name="Attempt">The attempt number.</param>
public sealed record QueueItemRunContext(Guid TenantId, Guid? ProjectId, Guid QueueId, Guid ItemId, Guid TriggerId, Guid WorkflowId, int Attempt);

/// <summary>Lets the host add work that must exist before one queue item's run is dispatched (host-neutral: the cycle knows nothing about what it is).</summary>
public interface IQueueItemRunStartHook
{
    /// <summary>Returns the contributor for the item's run, or null when this item needs nothing.</summary>
    /// <param name="context">The item and its queue, trigger and workflow ids.</param>
    /// <returns>The contributor the one start seam runs after the run row exists and before dispatch, or null.</returns>
    AgentPlatform.WebApiGateway.Application.Interfaces.IRunPreDispatchContributor? ForItem(QueueItemRunContext context);
}

/// <summary>The item events the consumer audits.</summary>
public enum QueueItemEvent
{
    /// <summary>A run was started for a claimed item.</summary>
    RunStarted,

    /// <summary>The item's run finished successfully and the item is Successful.</summary>
    Succeeded,

    /// <summary>The item's run failed or was cancelled; the item was retried or is Failed.</summary>
    Failed,

    /// <summary>The claim was given back without a retry (quota full, workflow not promoted, target invalid, consumer denied).</summary>
    Deferred,

    /// <summary>The stale-claim sweep recovered the item.</summary>
    Recovered,
}

/// <summary>One audited item event. Ids and counts only: never the payload, never an error text.</summary>
/// <param name="Event">What happened.</param>
/// <param name="TenantId">The queue's tenant.</param>
/// <param name="ProjectId">The queue's project, if any.</param>
/// <param name="QueueId">The queue.</param>
/// <param name="ItemId">The item, when the event concerns one (null for a trigger-level deferral).</param>
/// <param name="TriggerId">The Queue trigger, if known.</param>
/// <param name="WorkflowId">The trigger's workflow, if known.</param>
/// <param name="RunId">The run, if any.</param>
/// <param name="Attempt">The attempt number, if any.</param>
/// <param name="WillRetry">For Failed: whether the item went back to New.</param>
/// <param name="ReasonCode">A fixed code for a deferral (QUOTA_EXCEEDED, NOT_PROMOTED, TARGET_INVALID, CONSUMER_DENIED).</param>
/// <param name="NewStatus">For Recovered: New or Abandoned.</param>
public sealed record QueueItemAuditRecord(
    QueueItemEvent Event,
    Guid TenantId,
    Guid? ProjectId,
    Guid QueueId,
    Guid? ItemId,
    Guid? TriggerId,
    Guid? WorkflowId,
    Guid? RunId,
    int? Attempt,
    bool? WillRetry,
    string? ReasonCode,
    string? NewStatus);

/// <summary>Writes the consumer's item events to the platform audit.</summary>
public interface IQueueConsumerAudit
{
    /// <summary>Records one event as the queue-consumer service principal. Never throws: a failed write is logged by the implementation (the item and link rows remain the durable record).</summary>
    /// <param name="record">What happened.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the write was attempted.</returns>
    Task RecordAsync(QueueItemAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>What the run store knows about a finished run, for the item's attempts history (build-queue-dispatch). Ids, times and counts only.</summary>
/// <param name="WorkflowVersionId">The run's pinned workflow version.</param>
/// <param name="CompletedAtUtc">When the run's row was marked complete, if it was.</param>
/// <param name="ApprovalCount">How many approval tasks the run raised.</param>
/// <param name="ApprovalWaitSeconds">Seconds the approvals waited (created to resolved; an unresolved one counts until the run ended).</param>
public sealed record QueueRunFacts(Guid WorkflowVersionId, DateTime? CompletedAtUtc, int ApprovalCount, long ApprovalWaitSeconds);

/// <summary>Narrow, read-only facts about a run (the version, the approvals). Every read is filtered by the run's tenant.</summary>
public interface IQueueRunFactsReader
{
    /// <summary>Reads the facts of one run of a tenant.</summary>
    /// <param name="tenantId">The queue's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The facts, or null when the run does not exist for the tenant.</returns>
    Task<QueueRunFacts?> ReadAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken);
}

/// <summary>Reads and writes an item's AttemptsData (the only writer of that column).</summary>
public interface IQueueItemHistoryStore
{
    /// <summary>Rewrites the item's AttemptsData under a row lock: reads the current text and the item's creation time, calls <paramref name="update"/> and stores its answer.</summary>
    /// <param name="tenantId">The queue's tenant (the item is reached through its queue, tenant-filtered).</param>
    /// <param name="itemId">The item.</param>
    /// <param name="update">Given the current AttemptsData (or null) and the item's CreatedAt (UTC), returns the new text.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>True when the item was found in the tenant and written.</returns>
    Task<bool> UpdateAsync(Guid tenantId, Guid itemId, Func<string?, DateTime, string> update, CancellationToken cancellationToken);
}
