// File: ApprovalNotification.cs
// The payload INotificationDispatcher hands to every INotificationChannel.SendAsync call - one
// per (task, recipient) pair, so a channel implementation never needs to know how assignee
// resolution works.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>What to notify a single recipient about a single approval task.</summary>
/// <param name="ApprovalTaskId">The task being notified about.</param>
/// <param name="RunId">The run that raised it, for context in the notification body.</param>
/// <param name="NodeId">The raising node, for context in the notification body.</param>
/// <param name="Recipient">Who to notify.</param>
/// <param name="SlaDeadline">When a decision is due.</param>
public sealed record ApprovalNotification(ApprovalTaskId ApprovalTaskId, RunId RunId, string NodeId, ResolvedAssignee Recipient, DateTimeOffset SlaDeadline);
