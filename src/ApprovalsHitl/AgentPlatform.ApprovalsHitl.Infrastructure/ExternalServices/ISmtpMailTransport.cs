// File: ISmtpMailTransport.cs
// The one seam SmtpEmailNotificationChannel depends on rather than System.Net.Mail.SmtpClient
// directly - kept as its own tiny interface (not the whole INotificationChannel) so unit tests can
// substitute a fake transport while still exercising the channel's real message-building and
// NotificationResult-mapping logic, the same "unit-test the adapter against a fake transport
// boundary, be honest that it's not integration-verified" shape build-credential-broker's
// VaultHttpSecretBackendTests already established for its own external HTTP dependency (there, a
// mocked HttpMessageHandler; here, this transport interface, since System.Net.Mail's SmtpClient
// has no HttpMessageHandler-equivalent seam to mock at).

namespace AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using System.Net.Mail;

/// <summary>Sends one already-constructed <see cref="MailMessage"/> over SMTP.</summary>
public interface ISmtpMailTransport
{
    /// <summary>
    /// Sends the given message. Throws on transport failure (unreachable relay, rejected
    /// recipient, etc.) - <see cref="SmtpEmailNotificationChannel"/> is the layer that converts
    /// that exception into a <see cref="Application.Models.NotificationResult"/>, per
    /// <see cref="Application.Interfaces.INotificationChannel"/>'s own "never throws" contract.
    /// </summary>
    /// <param name="message">The message to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SendAsync(MailMessage message, CancellationToken cancellationToken);
}
