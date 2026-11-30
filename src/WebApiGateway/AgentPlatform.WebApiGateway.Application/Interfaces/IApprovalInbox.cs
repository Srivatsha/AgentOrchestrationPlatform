// File: IApprovalInbox.cs
// The read model behind the Console's approval inbox and decision dialog (section 22): the Approvals
// service decides WHICH tasks the caller may see; this side adds what a person needs to decide -
// workflow name and version, the node's display name, the run's input and the preceding node's output.
// IApprovalTaskListReader is the enrichment port (reads the tables this component joins but does not
// own); IApprovalInbox composes it with IApprovalTaskService and the run trace.

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One approval task as the inbox shows it.</summary>
/// <param name="TaskId">The task.</param>
/// <param name="RunId">The run that raised it.</param>
/// <param name="NodeId">The approval node.</param>
/// <param name="NodeName">The node's display name from the graph, or its id when it has none.</param>
/// <param name="AssigneeKind">"role" or "user".</param>
/// <param name="Assignee">The real assignee: the role name, or the user's display name. Never a placeholder.</param>
/// <param name="Status">Pending, Resolved or Cancelled.</param>
/// <param name="CreatedAt">When the task was raised.</param>
/// <param name="SlaDeadline">When the task breaches its SLA.</param>
/// <param name="WorkflowId">The run's workflow.</param>
/// <param name="WorkflowName">That workflow's name.</param>
/// <param name="WorkflowVersionNumber">The version number the run executes.</param>
/// <param name="ResolvedBy">Who resolved it.</param>
/// <param name="ResolvedByName">That person's display name.</param>
/// <param name="Decision">Approved or Rejected.</param>
/// <param name="Comment">The resolver's comment.</param>
/// <param name="ResolvedAt">When it was resolved, or closed by cancellation.</param>
/// <param name="ProjectId">The run's workflow's project, or null when it has none (added by build-workflow-names-per-project: workflow names repeat across projects, so the inbox shows the project beside the name).</param>
public sealed record ApprovalTaskView(
    Guid TaskId,
    Guid RunId,
    string NodeId,
    string NodeName,
    string AssigneeKind,
    string Assignee,
    string Status,
    DateTime CreatedAt,
    DateTime SlaDeadline,
    Guid? WorkflowId,
    string? WorkflowName,
    int? WorkflowVersionNumber,
    Guid? ResolvedBy,
    string? ResolvedByName,
    string? Decision,
    string? Comment,
    DateTime? ResolvedAt,
    Guid? ProjectId = null);

/// <summary>A task plus the context a decision needs.</summary>
/// <param name="Task">The task.</param>
/// <param name="RunInputJson">The run's input payload, shortened to the display limit.</param>
/// <param name="PrecedingOutputJson">What the node before the approval produced, shortened to the display limit; null when unknown.</param>
/// <param name="Truncated">True when either value was shortened.</param>
public sealed record ApprovalTaskDetailView(ApprovalTaskView Task, string? RunInputJson, string? PrecedingOutputJson, bool Truncated);

/// <summary>Reads task rows with names; tenant-scoped, in the order of the ids given.</summary>
public interface IApprovalTaskListReader
{
    /// <summary>Enriches the given task ids.</summary>
    /// <param name="tenantId">The caller's tenant; ids belonging to another tenant are simply absent from the result.</param>
    /// <param name="taskIds">The ids the Approvals service said the caller may see.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>One view per id found, in the order of <paramref name="taskIds"/>.</returns>
    Task<IReadOnlyList<ApprovalTaskView>> GetAsync(TenantId tenantId, IReadOnlyList<Guid> taskIds, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null);

    /// <summary>Reads the run's input payload, tenant-scoped.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The input JSON, or null.</returns>
    Task<string?> GetRunInputAsync(Guid runId, TenantId tenantId, CancellationToken cancellationToken = default);
}

/// <summary>One page of enriched tasks plus the total the caller may see in that list (build-console-pagination).</summary>
/// <param name="Items">The tasks of the requested page.</param>
/// <param name="TotalCount">How many tasks the caller may see in this list across all pages.</param>
public sealed record ApprovalTaskViewPage(IReadOnlyList<ApprovalTaskView> Items, int TotalCount);

/// <summary>The inbox the Console reads.</summary>
public interface IApprovalInbox
{
    /// <summary>Lists tasks the caller may see.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="state">Pending or closed.</param>
    /// <param name="limit">Most rows.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The enriched tasks.</returns>
    Task<IReadOnlyList<ApprovalTaskView>> ListAsync(TenantId tenantId, ApprovalListState state, int limit, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null);

    /// <summary>Lists ONE page of the tasks the caller may see; only that page's ids are enriched.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="state">Pending or closed.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="accessibleProjectIds">Defense-in-depth project filter for the enrichment (null = unrestricted).</param>
    /// <param name="filter">Optional project, SLA and decided-since narrowing; null means none.</param>
    /// <returns>The enriched page and the total the caller may see.</returns>
    Task<ApprovalTaskViewPage> ListPageAsync(TenantId tenantId, ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null, ApprovalListFilterSpec? filter = null);

    /// <summary>Reads one task with its decision context.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="taskId">The task.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The detail.</returns>
    /// <exception cref="Domain.Exceptions.ApprovalTaskNotFoundException">No such task visible to the caller (identical for another tenant's task).</exception>
    Task<ApprovalTaskDetailView> GetAsync(TenantId tenantId, Guid taskId, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null);
}
