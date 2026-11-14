// File: InstantMailTransport.cs
// An in-memory ISmtpMailTransport for Approvals test hosts: it accepts every message immediately and records it. The real
// SmtpMailTransport against a closed port 25 costs seconds per refused connection on Windows, which made the Approvals API
// suite take minutes; the notification code above the transport (message building, per-recipient dispatch, the delivery log) still runs.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.Collections.Concurrent;
using System.Net.Mail;

using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

/// <summary>Accepts mail instantly and keeps the recipients.</summary>
public sealed class InstantMailTransport : ISmtpMailTransport
{
    private readonly ConcurrentQueue<string> _recipients = new();

    /// <summary>Gets the recipients of every message accepted so far.</summary>
    public IReadOnlyCollection<string> Recipients => _recipients.ToArray();

    /// <inheritdoc />
    public Task SendAsync(MailMessage message, CancellationToken cancellationToken)
    {
        foreach (var to in message.To)
        {
            _recipients.Enqueue(to.Address);
        }

        return Task.CompletedTask;
    }
}
