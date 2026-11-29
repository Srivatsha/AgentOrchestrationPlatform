// File: SmtpDetailsRules.cs
// The pure rules of a mailbox connection's "This connection can send email" details (build-send-email-step, owner decision 2 of 2026-11-29: SMTP only). Used by the connection wizard's
// save and approval (AgentCatalog's MailboxDetailsChecker) and by the Runner before it connects, so a detail the wizard accepts is exactly one the Runner accepts.
//   * server: 1 to 253 characters with no whitespace, control character, slash, backslash, @, ? or # (the same rule as the IMAP server);
//   * port: 1 to 65535. Security is startTls (usually port 587), implicitTls (usually port 465) or none. "none" is accepted ONLY on port 25: whether the environment is Development is
//     decided where the environment is known (the Runner refuses "none" outside Development with SERVER_NOT_ALLOWED before any connection, and the Broker approves the destination only);
//   * Send as: one plain mailbox (OutgoingMailRules.IsValidAddress): it is the From address of every message, fixed by the approved revision, never a workflow property.
// Shape only: the fixed protections (metadata, link-local, loopback outside Development, the platform's own endpoints) are applied by the Runner at the socket.

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>Normalised SMTP send details.</summary>
/// <param name="Server">The SMTP server name.</param>
/// <param name="Port">The SMTP port.</param>
/// <param name="Security">startTls, implicitTls or none.</param>
/// <param name="SendAs">The From address.</param>
public sealed record SmtpDetailsValue(string Server, int Port, string Security, string SendAs);

/// <summary>The SMTP details rules.</summary>
public static class SmtpDetailsRules
{
    /// <summary>The submission port that carries STARTTLS.</summary>
    public const int SubmissionPort = 587;

    /// <summary>The SMTPS port (TLS from the first byte).</summary>
    public const int ImplicitTlsPort = 465;

    /// <summary>The plain SMTP port, the only one that accepts security "none" (Development only).</summary>
    public const int PlainPort = 25;

    /// <summary>Checks and normalises SMTP send details.</summary>
    /// <param name="server">The SMTP server name.</param>
    /// <param name="port">The port, or null for 587.</param>
    /// <param name="security">startTls, implicitTls or none, or null for startTls (587) / implicitTls (465).</param>
    /// <param name="sendAs">The Send as address.</param>
    /// <returns>The normalised details and no problems, or null and the problems (codes and field names only, never a submitted value).</returns>
    /// <remarks>
    /// Steps:
    /// 1. The server must be 1 to 253 characters with no whitespace, control character, slash, backslash, @, ? or # (SERVER_INVALID).
    /// 2. The port must be 1 to 65535 (PORT_INVALID); the security defaults to implicitTls on 465 and startTls otherwise, and must be one of the three modes (SECURITY_INVALID).
    /// 3. "none" is only valid on port 25 (SECURITY_INVALID).
    /// 4. Send as must be one plain mailbox (SEND_AS_INVALID).
    /// </remarks>
    public static (SmtpDetailsValue? Value, IReadOnlyList<IntakeRuleProblem> Problems) Check(string? server, int? port, string? security, string? sendAs)
    {
        var problems = new List<IntakeRuleProblem>();
        var trimmedServer = server?.Trim();
        var effectivePort = port ?? SubmissionPort;
        var effectiveSecurity = string.IsNullOrWhiteSpace(security)
            ? (effectivePort == ImplicitTlsPort ? MailboxSecurityModes.ImplicitTls : MailboxSecurityModes.StartTls)
            : security.Trim();
        var from = sendAs?.Trim();

        if (string.IsNullOrEmpty(trimmedServer) || trimmedServer.Length > 253 || trimmedServer.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '@' or '?' or '#'))
        {
            problems.Add(new IntakeRuleProblem("SERVER_INVALID", "smtpServer"));
        }

        if (effectivePort is < 1 or > 65535)
        {
            problems.Add(new IntakeRuleProblem("PORT_INVALID", "smtpPort"));
        }

        if (effectiveSecurity is not (MailboxSecurityModes.StartTls or MailboxSecurityModes.ImplicitTls or MailboxSecurityModes.None)
            || (effectiveSecurity == MailboxSecurityModes.None && effectivePort != PlainPort))
        {
            problems.Add(new IntakeRuleProblem("SECURITY_INVALID", "smtpSecurity"));
        }

        if (string.IsNullOrEmpty(from) || !OutgoingMailRules.IsValidAddress(from))
        {
            problems.Add(new IntakeRuleProblem("SEND_AS_INVALID", "sendAs"));
        }

        return problems.Count > 0 ? (null, problems) : (new SmtpDetailsValue(trimmedServer!, effectivePort, effectiveSecurity, from!), problems);
    }
}
