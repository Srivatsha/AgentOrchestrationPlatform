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

    /// <summary>Enables or disables a trigger of the given workflow.</summary>
    /// <returns>The updated trigger, or null if no such trigger exists on that workflow.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is missing or belongs to another tenant.</exception>
    Task<TriggerSummary?> SetEnabledAsync(WorkflowId workflowId, TriggerId triggerId, bool enabled, CancellationToken cancellationToken = default);
}
