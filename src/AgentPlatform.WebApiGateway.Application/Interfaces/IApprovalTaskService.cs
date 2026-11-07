// File: IApprovalTaskService.cs
// The Gateway's port to the Approvals service (component-technical-specification.md sections 3, 5
// and 22). It started life as a mirror of build-approvals-hitl's interface with a placeholder
// implementation that always failed; section 22 replaced the placeholder with a real HTTP
// implementation (Infrastructure/ExternalServices/HttpApprovalTaskService.cs) that FORWARDS THE
// CALLER'S OWN TOKEN to the Approvals API. Who may resolve a task is therefore decided by the
// Approvals service from the validated token - this Gateway never sends, and never trusts, a
// resolver id of its own.
//
// ResolveAsync keeps the exact signature fixed in section 5. Its resolver argument identifies the
// caller for logging only; the Approvals API reads the resolver from the forwarded token.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Which approval tasks a list asks for.</summary>
public enum ApprovalListState
{
    /// <summary>Tasks still waiting for a decision.</summary>
    Pending,

    /// <summary>Tasks already closed: resolved, or cancelled with their run.</summary>
    Closed,
}

/// <summary>Resolves and lists approval tasks through the Approvals service, as the caller.</summary>
public interface IApprovalTaskService
{
    /// <summary>Resolves a pending task as the caller.</summary>
    /// <param name="taskId">The task.</param>
    /// <param name="decision">Approved or Rejected.</param>
    /// <param name="resolver">The caller (for logging; the Approvals API reads the resolver from the forwarded token).</param>
    /// <param name="comment">Optional comment.</param>
    /// <exception cref="Domain.Exceptions.TaskAlreadyResolvedException">The Approvals API answered 409: someone else already handled it.</exception>
    /// <exception cref="Domain.Exceptions.ApprovalNotPermittedException">The Approvals API answered 403.</exception>
    /// <exception cref="Domain.Exceptions.ApprovalTaskNotFoundException">The Approvals API answered 404.</exception>
    /// <exception cref="Domain.Exceptions.ApprovalsServiceUnavailableException">The Approvals API could not be reached or failed.</exception>
    Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment);

    /// <summary>Lists the ids of tasks the caller may see, in the order the Approvals service returns them.</summary>
    /// <param name="state">Pending or closed.</param>
    /// <param name="limit">Most ids to return for the closed list.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Task ids the caller may resolve (pending) or may see (closed).</returns>
    /// <exception cref="Domain.Exceptions.ApprovalsServiceUnavailableException">The Approvals API could not be reached or failed.</exception>
    Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(ApprovalListState state, int limit, CancellationToken cancellationToken = default);
}
