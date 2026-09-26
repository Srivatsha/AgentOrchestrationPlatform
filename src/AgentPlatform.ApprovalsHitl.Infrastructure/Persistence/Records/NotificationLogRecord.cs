// File: NotificationLogRecord.cs
// The EF Core mapped shape of hitl.NotificationLog (data-model-specification.md §4.4) - a 1:many
// child of ApprovalTaskRecord, written once per (task, channel, recipient) delivery attempt.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core mapped shape of one row in <c>hitl.NotificationLog</c>.</summary>
public sealed class NotificationLogRecord
{
    /// <summary>Primary key.</summary>
    public Guid NotificationId { get; set; }

    /// <summary>FK to <c>hitl.ApprovalTasks</c>.</summary>
    public Guid ApprovalTaskId { get; set; }

    /// <summary>The channel name, e.g. "Email"/"Teams"/"Slack".</summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>The channel-specific address the notification was sent to.</summary>
    public string SentTo { get; set; } = string.Empty;

    /// <summary>When the send was attempted.</summary>
    public DateTime SentAt { get; set; }

    /// <summary>The channel's own reported delivery status.</summary>
    public string DeliveryStatus { get; set; } = string.Empty;
}
