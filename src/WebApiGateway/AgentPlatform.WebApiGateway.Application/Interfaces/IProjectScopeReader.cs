// File: IProjectScopeReader.cs
// Resolves "which project does this resource belong to" for resources the Gateway addresses by their own
// id (a work queue, an approval task, a Studio comment), so a controller can apply the project-membership
// rule (owner decision 2026-11-12) before it touches the resource. Reuses WorkflowProjectLookup: Exists is
// false for a missing, deleted or other-tenant resource (all the same outcome) and ProjectId is null for a
// resource with no project ("no project": unchanged behaviour, flagged as an owner decision).
//
// Workflows themselves are resolved by IWorkflowProjectReader and runs by IRunListStore.GetDetailsAsync.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Resolves the owning project of a queue, an approval task or a Studio comment.</summary>
public interface IProjectScopeReader
{
    /// <summary>Resolves the project of a work queue.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="queueId">The queue id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Exists false when the queue is missing in this tenant; otherwise its (possibly null) project.</returns>
    Task<WorkflowProjectLookup> OfQueueAsync(Guid tenantId, Guid queueId, CancellationToken ct);

    /// <summary>Resolves the project of an approval task through its run and workflow.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="taskId">The approval task id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Exists false when the task is missing in this tenant; otherwise the workflow's (possibly null) project.</returns>
    Task<WorkflowProjectLookup> OfApprovalTaskAsync(Guid tenantId, Guid taskId, CancellationToken ct);

    /// <summary>Resolves the project of a Studio workflow comment through its workflow.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="commentId">The comment id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Exists false when the comment is missing in this tenant; otherwise the workflow's (possibly null) project.</returns>
    Task<WorkflowProjectLookup> OfWorkflowCommentAsync(Guid tenantId, Guid commentId, CancellationToken ct);
}
