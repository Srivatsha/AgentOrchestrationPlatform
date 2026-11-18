// File: IApprovalTaskStore.cs
// The SRP split component-technical-specification.md §5 names explicitly: "IApprovalTaskStore,
// INotificationDispatcher, and ISlaMonitor are separate; a change to how Teams notifications are
// formatted never touches task-storage code." This is the pure persistence port - insert, tenant-
// checked lookup, and the one atomic conditional-update method the whole chunk's Definition of
// Done hinges on. TryResolveAsync returns a structured ApprovalResolutionOutcome rather than
// throwing directly, so ApprovalTaskService (Application/Services) - not this port - decides which
// Domain exception a given outcome becomes; keeping exception-shaping out of the persistence layer
// is what lets the concurrency test assert on the outcome value directly if it chooses to.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Persistence port for <c>hitl.ApprovalTasks</c>.</summary>
public interface IApprovalTaskStore
{
    /// <summary>Inserts a brand-new Pending task row.</summary>
    /// <param name="task">The task to insert, already constructed via <see cref="ApprovalTask.Create"/>.</param>
    Task InsertAsync(ApprovalTask task);

    /// <summary>
    /// Reads one task, resolved through the tenant-filtered <c>execution.RunHistory</c> parent
    /// first - see <c>ApprovalsHitlDbContext</c>'s file header for why this table has no
    /// <c>TenantId</c> column of its own.
    /// </summary>
    /// <param name="taskId">The task to read.</param>
    /// <returns>The task, or <see langword="null"/> if it does not exist or belongs to a different tenant.</returns>
    Task<ApprovalTask?> FindByIdAsync(ApprovalTaskId taskId);

    /// <summary>
    /// The one method this chunk's Definition of Done is built around: an atomic, conditional
    /// <c>UPDATE ... WHERE Status = 'Pending'</c> - never a read-then-write - so a genuine
    /// concurrent double-resolve leaves exactly one caller's outcome as
    /// <see cref="ApprovalResolutionOutcome.Resolved"/>.
    /// </summary>
    /// <param name="taskId">The task to resolve.</param>
    /// <param name="decision">The decision being recorded.</param>
    /// <param name="resolver">Who is resolving it - already authorization-checked by the caller.</param>
    /// <param name="comment">An optional free-text comment.</param>
    /// <param name="resolvedAt">When the resolution happened.</param>
    /// <returns>
    /// <see cref="ApprovalResolutionOutcome.Resolved"/> if this call won the race;
    /// <see cref="ApprovalResolutionOutcome.AlreadyResolved"/> if the row existed, in the
    /// caller's tenant, but was no longer Pending; <see cref="ApprovalResolutionOutcome.NotFound"/>
    /// if no such row is visible to the caller's tenant at all.
    /// </returns>
    Task<ApprovalResolutionOutcome> TryResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment, DateTimeOffset resolvedAt);

    /// <summary>
    /// Lists every still-Pending task whose SLA deadline has passed as of <paramref name="asOf"/>
    /// and which has not already been escalated - a system-level, cross-tenant read with no
    /// ambient tenant to scope by, used only by the SLA monitor sweep. See
    /// <c>ApprovalsHitlDbContext</c>'s header for why this is safe: neither
    /// <c>hitl.ApprovalTasks</c> nor <c>hitl.SlaEscalations</c> implements <c>IHasTenant</c>, so
    /// there is no filter to bypass here.
    /// </summary>
    /// <param name="asOf">The instant to evaluate breach against (injected, for a fake-clock test).</param>
    Task<IReadOnlyList<ApprovalTask>> GetBreachedUnescalatedPendingTasksAsync(DateTimeOffset asOf);

    /// <summary>
    /// Resolves the owning tenant for a given task's run, bypassing the ambient tenant filter -
    /// used only by the SLA monitor (a system-level job with no ambient tenant of its own) to
    /// route an escalation to the right tenant's override role.
    /// </summary>
    /// <param name="runId">The run to resolve the tenant for.</param>
    Task<Guid> GetOwningTenantIdAsync(RunId runId);

    /// <summary>Atomically closes every still-Pending task of a run as Cancelled (tenant-checked).</summary>
    /// <param name="runId">The cancelled run.</param>
    /// <param name="cancelledAt">Recorded as the closing time.</param>
    /// <returns>The number of tasks closed.</returns>
    Task<int> CancelPendingForRunAsync(RunId runId, DateTimeOffset cancelledAt);

    /// <summary>
    /// Finds a task for the same run and node that is still Pending (tenant-filtered through the run).
    /// CreateAsync uses it to be idempotent: the Runner's activity can be delivered twice (a lock expiry,
    /// a restart between the HTTP call and the activity's completion), and a second delivery must not
    /// leave a second pending task for the same gate.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The approval node.</param>
    /// <returns>The pending task, or <see langword="null"/>.</returns>
    Task<ApprovalTask?> FindPendingForNodeAsync(RunId runId, string nodeId);

    /// <summary>
    /// Resolves the project of a run's workflow (run -> workflow version -> workflow definition), constrained
    /// to the ambient tenant. Null when the workflow has no project or the chain does not resolve.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <returns>The project id, or null.</returns>
    Task<Guid?> GetProjectIdAsync(RunId runId);

    /// <summary>
    /// Resolves the project of a run's workflow for an EXPLICIT tenant, independent of any ambient tenant (the SLA sweep has none).
    /// NotFound when the run/version/definition chain does not resolve in that tenant (callers must fail closed),
    /// NoProject when it resolves but the workflow has no project, Project(id) otherwise.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The run's owning tenant.</param>
    /// <returns>The three-way lookup result.</returns>
    Task<Models.RunProjectLookup> GetProjectIdForTenantAsync(RunId runId, Guid tenantId);

    /// <summary>
    /// Whether the run exists AND belongs to the ambient (acting) tenant. A service caller (the Agent Runner) acts for exactly one tenant;
    /// this confirms the run in its request is that tenant's. Foreign and missing runs both return false, so they are indistinguishable.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <returns>True when the run exists in the acting tenant.</returns>
    Task<bool> RunBelongsToActingTenantAsync(RunId runId);
}
