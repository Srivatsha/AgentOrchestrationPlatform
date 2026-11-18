// File: INotificationDispatcher.cs
// The SRP collaborator component-technical-specification.md §5 names: "a change to how Teams
// notifications are formatted never touches task-storage code." This is the fan-out orchestration
// - resolve assignees to contactable identities, send through every registered INotificationChannel,
// log every attempt - kept entirely separate from IApprovalTaskStore. Deliverables' "task creation
// never fails because a notification channel is down" is enforced HERE: DispatchAsync itself never
// throws (each channel's own SendAsync already can't, per INotificationChannel's LSP contract, and
// any unexpected exception from a misbehaving channel is caught and logged, never rethrown).

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Domain.Entities;

/// <summary>Fans an approval task out through every configured <see cref="INotificationChannel"/>.</summary>
public interface INotificationDispatcher
{
    /// <summary>
    /// Resolves <paramref name="task"/>'s assignee rule to concrete recipients and sends a
    /// notification to each through every registered channel. Never throws - every failure mode
    /// (an unresolvable assignee, a channel outage, an unexpected exception) is logged and
    /// swallowed, since notification delivery must never block or fail task creation.
    /// </summary>
    /// <param name="task">The newly created task to notify about.</param>
    /// <param name="tenantId">The task's owning tenant, for scoping assignee resolution.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken);
}
