// File: SmtpMailTransport.cs
// The real, functional ISmtpMailTransport - a thin wrapper over System.Net.Mail.SmtpClient (part
// of the .NET 8 shared framework; no extra NuGet package needed for a real SMTP client). This is
// the one place in the whole component a concrete external-service SDK is referenced, per the
// Project structure convention's "ExternalServices/: the one place a concrete SDK is referenced."
//
// HONESTY NOTE, matching build-credential-broker's own VaultHttpSecretBackend precedent exactly:
// no real SMTP relay is reachable from this development machine, so this class is exercised only
// by SmtpEmailNotificationChannelTests against a fake ISmtpMailTransport, never against a live
// server - it is a real, functional SMTP client implementation, but NOT integration-verified here.
// That gap is reported plainly in this chunk's completion report, not silently assumed away.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using System.Net.Mail;

/// <summary>Real SMTP transport backed by <see cref="System.Net.Mail.SmtpClient"/>.</summary>
public sealed class SmtpMailTransport : ISmtpMailTransport, IDisposable
{
    private readonly SmtpClient _client;

    /// <summary>Creates the transport against the given SMTP host/port.</summary>
    /// <param name="host">The SMTP relay's hostname.</param>
    /// <param name="port">The SMTP relay's port.</param>
    public SmtpMailTransport(string host, int port)
    {
        _client = new SmtpClient(host, port);
    }

    /// <inheritdoc />
    public Task SendAsync(MailMessage message, CancellationToken cancellationToken) =>
        _client.SendMailAsync(message, cancellationToken);

    /// <summary>Releases the underlying <see cref="SmtpClient"/>.</summary>
    public void Dispose() => _client.Dispose();
}
