// File: ITriggerAdminService.cs
// The management side of triggers (list / create / enable-disable), tenant-scoped through the
// owning workflow. Deliberately separate from ITriggerScheduler (ISP): the scheduler FIRES triggers
// with no tenant context at all, while administering one is always done on behalf of an
// authenticated user in a tenant.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Tenant-scoped trigger management for Studio.</summary>
public interface ITriggerAdminService
{
    /// <summary>Lists a workflow's triggers.</summary>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    Task<IReadOnlyList<TriggerSummary>> ListAsync(WorkflowId workflowId, CancellationToken cancellationToken = default);

    /// <summary>Creates an enabled Cron trigger.</summary>
    /// <param name="workflowId">The workflow the trigger will run.</param>
    /// <param name="cronExpression">A standard 5-field cron expression, evaluated in UTC.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <exception cref="ArgumentException">The cron expression is not valid.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    Task<CreatedTrigger> CreateCronAsync(WorkflowId workflowId, string cronExpression, CancellationToken cancellationToken = default);

    /// <summary>Creates an enabled Webhook trigger with a freshly generated shared secret (returned once).</summary>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    Task<CreatedTrigger> CreateWebhookAsync(WorkflowId workflowId, CancellationToken cancellationToken = default);

    /// <summary>Creates an enabled Queue trigger: one run per item of the named queue (build-queue-consumer).</summary>
    /// <param name="workflowId">The workflow each item will run.</param>
    /// <param name="queueId">The queue to consume; must exist in the workflow's tenant AND project.</param>
    /// <param name="maxConcurrency">The most runs of this trigger active at once; null means 1. At least 1 and at most the tenant ceiling.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <exception cref="ArgumentException">The limit is below 1 or above the tenant ceiling.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    /// <exception cref="Domain.Exceptions.QueueTargetNotFoundException">The queue is missing, in another project or in another tenant (all the same answer).</exception>
    Task<CreatedTrigger> CreateQueueAsync(WorkflowId workflowId, Guid queueId, int? maxConcurrency, CancellationToken cancellationToken = default);

    /// <summary>Changes a Queue trigger's concurrency limit.</summary>
    /// <returns>The updated trigger, or null if no such Queue trigger exists on that workflow.</returns>
    /// <exception cref="ArgumentException">The limit is below 1 or above the tenant ceiling.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    /// <exception cref="Domain.Exceptions.QueueTargetNotFoundException">The trigger's queue is no longer in the workflow's tenant and project.</exception>
    Task<TriggerSummary?> UpdateQueueTriggerAsync(WorkflowId workflowId, TriggerId triggerId, int maxConcurrency, CancellationToken cancellationToken = default);

    /// <summary>Enables or disables a trigger of the given workflow. Enabling a Queue trigger re-checks that its queue is still in the workflow's tenant and project.</summary>
    /// <returns>The updated trigger, or null if no such trigger exists on that workflow.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    /// <exception cref="Domain.Exceptions.QueueTargetNotFoundException">Enabling a Queue trigger whose queue is no longer a valid target.</exception>
    Task<TriggerSummary?> SetEnabledAsync(WorkflowId workflowId, TriggerId triggerId, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Deletes a trigger of the given workflow (a soft delete: the row stays for the history of the runs it started, and every consumer ignores it).</summary>
    /// <returns>The deleted trigger as it was, or null if no such trigger exists on that workflow.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    Task<TriggerSummary?> DeleteAsync(WorkflowId workflowId, TriggerId triggerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="work"/> (a change plus its required audit write) inside one database transaction on this service's context: committed when it returns, rolled back when it throws,
    /// so a change whose Granted audit row could not be written never stands (and a worker never sees it).
    /// </summary>
    /// <typeparam name="T">The work's result.</typeparam>
    /// <param name="work">The change and its audit write; receives the cancellation token.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    Task<T> RunAtomicallyAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);
}
