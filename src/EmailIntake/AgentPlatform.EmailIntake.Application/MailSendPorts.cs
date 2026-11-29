// File: MailSendPorts.cs
// The send port of the "Send email" step (build-send-email-step). IMailSender is the ONE seam the Runner's step executor sends through; it is implemented in the MailKit adapter
// (EmailIntake.MailKit.SmtpMailSender), so Domain, Application and Infrastructure never reference a mail library. The caller has already:
//   * validated and composed the message (OutgoingMailComposer: addresses, headers, subject, sanitised HTML, attachment);
//   * put the SMTP destination to the credential host policy and received the login from the Credential Broker for THIS ONE send (the lease is the caller's; the adapter only uses the material).
// The adapter connects only to the approved host and port it is given, with certificate validation on and bounded timeouts, and maps every failure to a fixed MailboxException code
// (never server text, which can hold an address). Nothing here holds a secret beyond the MailboxCredential the caller disposes.

using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Where a message is sent (the approved connection revision's SMTP details; never from a request).</summary>
/// <param name="Server">The SMTP server name or IP literal.</param>
/// <param name="Port">The SMTP port.</param>
/// <param name="Security">startTls, implicitTls or none (none only in Development, port 25).</param>
public sealed record SmtpTarget(string Server, int Port, string Security);

/// <summary>What a successful send returns.</summary>
/// <param name="MessageId">The Message-Id of the sent message (without angle brackets).</param>
/// <param name="SentAt">When the server accepted the message.</param>
public sealed record MailSendResult(string MessageId, DateTimeOffset SentAt);

/// <summary>Sends one message over SMTP.</summary>
public interface IMailSender
{
    /// <summary>Connects, authenticates and sends one message. Never retries.</summary>
    /// <param name="target">The approved SMTP destination.</param>
    /// <param name="credential">The leased login (username and password) for this one send.</param>
    /// <param name="mail">The validated message.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The Message-Id and the time.</returns>
    /// <exception cref="MailboxException">With a fixed code on any failure (SERVER_NOT_ALLOWED, ADDRESS_NOT_ALLOWED, DNS_FAILED, CONNECT_FAILED, TLS_FAILED, AUTH_FAILED, SEND_REFUSED, TIMEOUT, SECRET_SHAPE_INVALID, PROTOCOL_ERROR, OUTCOME_UNKNOWN: a timeout or I/O error after the message transfer began).</exception>
    Task<MailSendResult> SendAsync(SmtpTarget target, MailboxCredential credential, OutgoingMail mail, CancellationToken cancellationToken);
}

/// <summary>The send-only error codes (the rest are in <see cref="MailboxErrorCodes"/>).</summary>
public static class MailSendErrorCodes
{
    /// <summary>The server refused the message, a recipient or the sender address (a 4xx or 5xx answer to MAIL, RCPT or DATA).</summary>
    public const string Refused = "SEND_REFUSED";

    /// <summary>A timeout or an I/O error after the message transfer began: the server may or may not have accepted the message. It is never retried.</summary>
    public const string OutcomeUnknown = "OUTCOME_UNKNOWN";
}

/// <summary>The plain text a send failure code stands for (the step error and the run page).</summary>
public static class MailSendErrorText
{
    /// <summary>Gets the plain sentence of a code.</summary>
    /// <param name="code">A MailboxErrorCodes, MailSendErrorCodes or OutgoingMailCodes value.</param>
    /// <returns>A sentence that never holds a server answer, an address or a secret.</returns>
    public static string For(string code) => code switch
    {
        MailboxErrorCodes.ServerNotAllowed => "The mail server is not allowed by the platform's fixed protections.",
        MailboxErrorCodes.AddressNotAllowed => "The mail server's address is not allowed by the platform's fixed protections.",
        MailboxErrorCodes.DnsFailed => "The mail server's name could not be found.",
        MailboxErrorCodes.ConnectFailed => "The mail server could not be reached.",
        MailboxErrorCodes.TlsFailed => "A secure connection to the mail server could not be made.",
        MailboxErrorCodes.AuthFailed => "The mail server did not accept the login.",
        MailboxErrorCodes.Timeout => "The mail server took too long to answer.",
        MailboxErrorCodes.SecretShapeInvalid => "The login does not have a username and password.",
        MailSendErrorCodes.Refused => "The mail server refused the message.",
        MailSendErrorCodes.OutcomeUnknown => "The mail server did not confirm delivery; the email may or may not have been sent. It was not retried.",
        _ => "The email could not be sent.",
    };
}
