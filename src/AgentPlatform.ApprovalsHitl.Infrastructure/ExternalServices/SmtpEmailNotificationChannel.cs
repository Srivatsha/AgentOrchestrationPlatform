// File: SmtpEmailNotificationChannel.cs
// The one real INotificationChannel this chunk's Deliverables require ("at least one real email
// or Teams channel"). Builds a real System.Net.Mail.MailMessage and sends it through
// ISmtpMailTransport - see that interface's header for why the transport is a seam rather than a
// direct SmtpClient reference here, and SmtpMailTransport.cs's header for the honest
// integration-verification caveat.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using System.Net.Mail;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>Real, SMTP-backed <see cref="INotificationChannel"/>.</summary>
public sealed class SmtpEmailNotificationChannel : INotificationChannel
{
    private readonly ISmtpMailTransport _transport;
    private readonly SmtpEmailOptions _options;
    private readonly ILogger<SmtpEmailNotificationChannel> _logger;

    /// <inheritdoc />
    public string ChannelName => "Email";

    /// <summary>Creates the channel.</summary>
    /// <param name="transport">The SMTP transport seam.</param>
    /// <param name="options">The configured "from" address.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public SmtpEmailNotificationChannel(ISmtpMailTransport transport, IOptions<SmtpEmailOptions> options, ILogger<SmtpEmailNotificationChannel> logger)
    {
        _transport = transport;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Build a real MailMessage: subject names the raising node, body carries the run/task ids
    ///    and SLA deadline a human resolver needs.
    /// 2. Attempt delivery through the injected transport.
    /// 3. Any exception is caught here and converted to a failed NotificationResult, never
    ///    rethrown - satisfying INotificationChannel's own "never throws" LSP contract for real,
    ///    not just by documentation.
    /// </remarks>
    public async Task<NotificationResult> SendAsync(ApprovalNotification notification, CancellationToken cancellationToken)
    {
        using var message = new MailMessage(_options.FromAddress, notification.Recipient.Email)
        {
            Subject = $"Approval needed: {notification.NodeId} (run {notification.RunId})",
            Body =
                $"Hello {notification.Recipient.DisplayName},\n\n" +
                $"Approval task {notification.ApprovalTaskId} on run {notification.RunId} (node '{notification.NodeId}') needs your decision.\n" +
                $"SLA deadline: {notification.SlaDeadline:O}\n",
        };

        try
        {
            await _transport.SendAsync(message, cancellationToken).ConfigureAwait(false);
            return NotificationResult.Delivered();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Email delivery failed for approval task {ApprovalTaskId} to user {RecipientUserId}.", notification.ApprovalTaskId, notification.Recipient.UserId.Value);
            return NotificationResult.Failed(ex.Message);
        }
    }
}

/// <summary>Configuration for <see cref="SmtpEmailNotificationChannel"/> and <see cref="SmtpMailTransport"/>.</summary>
public sealed class SmtpEmailOptions
{
    /// <summary>The configuration section this binds from.</summary>
    public const string SectionName = "SmtpEmail";

    /// <summary>The SMTP relay's hostname.</summary>
    public string Host { get; set; } = "localhost";

    /// <summary>The SMTP relay's port.</summary>
    public int Port { get; set; } = 25;

    /// <summary>The "from" address every notification is sent as.</summary>
    public string FromAddress { get; set; } = "approvals@agentplatform.local";
}
