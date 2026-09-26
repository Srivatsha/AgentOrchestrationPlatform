// File: NotificationDispatcher.cs
// The concrete INotificationDispatcher - resolves assignees, fans out through every registered
// INotificationChannel, logs each attempt. This is the ONE place that swallows an unexpected
// exception from a misbehaving channel (defense in depth beyond INotificationChannel's own "never
// throws" LSP contract), so a single bad channel implementation can never take down fan-out to the
// others, still less block the task creation that already happened before this ever runs.

namespace AgentPlatform.ApprovalsHitl.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Entities;

/// <summary>The concrete <see cref="INotificationDispatcher"/>.</summary>
public sealed class NotificationDispatcher : INotificationDispatcher
{
    private readonly IReadOnlyList<INotificationChannel> _channels;
    private readonly IAssigneeResolutionService _assigneeResolver;
    private readonly IApprovalNotificationLogStore _logStore;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NotificationDispatcher> _logger;

    /// <summary>Creates the dispatcher.</summary>
    /// <param name="channels">Every registered channel (OCP - new channels are added here, this class never changes).</param>
    /// <param name="assigneeResolver">Resolves the task's rule to concrete recipients.</param>
    /// <param name="logStore">Persistence port for <c>hitl.NotificationLog</c>.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public NotificationDispatcher(
        IEnumerable<INotificationChannel> channels,
        IAssigneeResolutionService assigneeResolver,
        IApprovalNotificationLogStore logStore,
        TimeProvider timeProvider,
        ILogger<NotificationDispatcher> logger)
    {
        _channels = channels.ToList();
        _assigneeResolver = assigneeResolver;
        _logStore = logStore;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the task's AssigneeRule to concrete recipients within its owning tenant.
    /// 2. For each recipient, for each registered channel, attempt delivery and record the
    ///    outcome to hitl.NotificationLog - every combination is attempted independently, so one
    ///    recipient's bad email address never prevents another recipient's Teams notification.
    /// 3. Any exception from a channel that violates its own "never throws" contract, or from the
    ///    assignee resolver itself, is caught and logged here, never rethrown - this method's own
    ///    contract (see INotificationDispatcher.cs) is that it never throws at all.
    /// </remarks>
    public async Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken)
    {
        try
        {
            var recipients = await _assigneeResolver.ResolveAsync(task.AssigneeRule, tenantId, cancellationToken).ConfigureAwait(false);

            foreach (var recipient in recipients)
            {
                var notification = new ApprovalNotification(task.ApprovalTaskId, task.RunId, task.NodeId, recipient, task.SlaDeadline);

                foreach (var channel in _channels)
                {
                    await SendThroughOneChannelAsync(channel, notification, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Notification dispatch failed while resolving assignees for approval task {ApprovalTaskId}.", task.ApprovalTaskId);
        }
    }

    /// <summary>Sends one notification through one channel, logging the outcome and swallowing any unexpected exception.</summary>
    /// <param name="channel">The channel to send through.</param>
    /// <param name="notification">What to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task SendThroughOneChannelAsync(INotificationChannel channel, ApprovalNotification notification, CancellationToken cancellationToken)
    {
        var sentAt = _timeProvider.GetUtcNow();
        NotificationResult result;

        try
        {
            result = await channel.SendAsync(notification, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Defense in depth beyond INotificationChannel's own LSP contract that SendAsync never
            // throws for an ordinary delivery failure - see that interface's file header.
            _logger.LogError(ex, "Notification channel {Channel} threw unexpectedly for approval task {ApprovalTaskId}.", channel.ChannelName, notification.ApprovalTaskId);
            result = NotificationResult.Failed($"Channel threw: {ex.Message}");
        }

        if (!result.Success)
        {
            _logger.LogWarning("Notification via {Channel} failed for approval task {ApprovalTaskId}: {Reason}", channel.ChannelName, notification.ApprovalTaskId, result.FailureReason);
        }

        await _logStore.RecordAsync(notification.ApprovalTaskId, channel.ChannelName, notification.Recipient.Email, sentAt, result).ConfigureAwait(false);
    }
}
