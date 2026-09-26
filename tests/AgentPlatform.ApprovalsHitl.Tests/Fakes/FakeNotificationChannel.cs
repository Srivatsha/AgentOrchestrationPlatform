// File: FakeNotificationChannel.cs
// A configurable INotificationChannel double: AlwaysFailingNotificationChannel proves
// ApprovalTaskService.CreateAsync's Deliverable ("task creation never fails because a
// notification channel is down") for real, by throwing from SendAsync itself (a channel that
// violates its own "never throws" contract) rather than merely returning a failed
// NotificationResult - the harder, more adversarial case.

namespace AgentPlatform.ApprovalsHitl.Tests.Fakes;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>A channel that always throws, simulating a channel implementation that violates its own "never throws" contract.</summary>
public sealed class AlwaysFailingNotificationChannel : INotificationChannel
{
    /// <inheritdoc />
    public string ChannelName => "AlwaysFailing";

    /// <summary>How many times <see cref="SendAsync"/> was called, for test assertions.</summary>
    public int CallCount { get; private set; }

    /// <inheritdoc />
    public Task<NotificationResult> SendAsync(ApprovalNotification notification, CancellationToken cancellationToken)
    {
        CallCount++;
        throw new InvalidOperationException("Simulated channel outage - this notification channel is down.");
    }
}

/// <summary>A channel that records every notification it was asked to send and reports success.</summary>
public sealed class RecordingNotificationChannel : INotificationChannel
{
    /// <inheritdoc />
    public string ChannelName => "Recording";

    /// <summary>Every notification this channel was asked to send, in order.</summary>
    public List<ApprovalNotification> Sent { get; } = new();

    /// <inheritdoc />
    public Task<NotificationResult> SendAsync(ApprovalNotification notification, CancellationToken cancellationToken)
    {
        Sent.Add(notification);
        return Task.FromResult(NotificationResult.Delivered());
    }
}
