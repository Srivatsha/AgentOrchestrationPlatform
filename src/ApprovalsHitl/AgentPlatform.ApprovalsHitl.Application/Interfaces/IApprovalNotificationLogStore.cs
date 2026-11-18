// File: IApprovalNotificationLogStore.cs
// Persistence port for hitl.NotificationLog - kept separate from IApprovalTaskStore (SRP) since
// notification-delivery bookkeeping and task-lifecycle state are genuinely independent concerns:
// a NotificationLog row is written once per channel per notified assignee and is never read back
// to drive task resolution logic.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Persistence port for <c>hitl.NotificationLog</c>.</summary>
public interface IApprovalNotificationLogStore
{
    /// <summary>Records one notification attempt.</summary>
    /// <param name="taskId">The task the notification concerns.</param>
    /// <param name="channel">The channel name (e.g. "Email").</param>
    /// <param name="sentTo">The channel-specific address the notification was sent to.</param>
    /// <param name="sentAt">When the send was attempted.</param>
    /// <param name="result">The channel's own reported outcome.</param>
    Task RecordAsync(ApprovalTaskId taskId, string channel, string sentTo, DateTimeOffset sentAt, NotificationResult result);
}
