// File: INotificationChannel.cs
// component-technical-specification.md §5's OCP extension point: "new notification channels
// implement INotificationChannel and are added to the dispatcher's registered list; the
// dispatcher's send loop is unchanged." LSP note from the same section: "every INotificationChannel
// must complete or fault via the same NotificationResult, so the dispatcher can fan out to all
// channels uniformly" - so this method signature never throws for an ordinary delivery failure
// (a bad address, an unreachable SMTP relay); it throws only for a genuine programming error,
// exactly like every other LSP-respecting implementation in this platform.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>A delivery mechanism for approval-task notifications (email, Teams, ...).</summary>
public interface INotificationChannel
{
    /// <summary>This channel's name, as recorded in <c>hitl.NotificationLog.Channel</c>.</summary>
    string ChannelName { get; }

    /// <summary>
    /// Attempts to deliver one notification. Never throws for an ordinary delivery failure -
    /// reports it via <see cref="NotificationResult"/> instead, so
    /// <see cref="INotificationDispatcher"/> can fan out to every configured channel uniformly
    /// regardless of which ones fail.
    /// </summary>
    /// <param name="notification">What to send and to whom.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether delivery succeeded, and if not, why.</returns>
    Task<NotificationResult> SendAsync(ApprovalNotification notification, CancellationToken cancellationToken);
}
