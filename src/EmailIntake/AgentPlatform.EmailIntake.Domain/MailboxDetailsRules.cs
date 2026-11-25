// File: MailboxDetailsRules.cs
// The pure rules of a mailbox connection's DETAILS (threat model email-intake.md 5.2; controls EI-C01, EI-C09): the ONE place that decides the shape of a mailbox
// connection's protocol, server, port, security mode and Graph mailbox address. Both callers use it: the intake routes' PUT draft/mailbox-details
// (IntakeService.ValidateDetails) and the connection wizard's one-transaction save and approval (AgentCatalog's MailboxDetailsChecker), so a detail the wizard
// accepts is exactly a detail the details route accepts. No plaintext mode exists: IMAP is implicitTls (993 by default) or startTls; Graph is always 443.
// Shape only: the fixed protections are applied by the Runner (MailboxTargetPolicy), and the Runner and the Broker send the login only to this revision's server and port.

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>Normalised mailbox connection details.</summary>
/// <param name="Protocol">imap or graph.</param>
/// <param name="Server">The IMAP server name (IMAP only), else null.</param>
/// <param name="Port">The port (443 for Graph).</param>
/// <param name="Security">implicitTls or startTls (IMAP only), else null.</param>
/// <param name="MailboxAddress">The one mailbox to read (Graph only), else null.</param>
public sealed record MailboxDetailsValue(string Protocol, string? Server, int Port, string? Security, string? MailboxAddress);

/// <summary>The details rules.</summary>
public static class MailboxDetailsRules
{
    /// <summary>The default IMAP port (TLS from the first byte).</summary>
    public const int DefaultImapPort = 993;

    /// <summary>The Graph port.</summary>
    public const int GraphPort = 443;

    /// <summary>Checks and normalises mailbox details.</summary>
    /// <param name="protocol">imap or graph (case-insensitive, trimmed).</param>
    /// <param name="server">The IMAP server name.</param>
    /// <param name="port">The IMAP port, or null for 993.</param>
    /// <param name="security">implicitTls or startTls, or null for implicitTls.</param>
    /// <param name="mailboxAddress">The Graph mailbox address.</param>
    /// <returns>The normalised details and no problems, or null and the problems (codes and field names only, never a submitted value).</returns>
    /// <remarks>
    /// Steps:
    /// 1. IMAP: the server must be 1 to 253 characters with no whitespace, control character, slash, backslash, @, ? or #; the port 1 to 65535 (default 993);
    ///    the security implicitTls or startTls (default implicitTls). The mailbox address is dropped.
    /// 2. Graph: the mailbox address must be 1 to 320 characters with exactly one @ and no whitespace, control character, slash, backslash, ? or #; port 443;
    ///    server and security are dropped.
    /// 3. Any other protocol is PROTOCOL_INVALID.
    /// </remarks>
    public static (MailboxDetailsValue? Value, IReadOnlyList<IntakeRuleProblem> Problems) Check(string? protocol, string? server, int? port, string? security, string? mailboxAddress)
    {
        var problems = new List<IntakeRuleProblem>();
        var normalizedProtocol = protocol?.Trim().ToLowerInvariant();
        if (normalizedProtocol == MailboxProtocols.Imap)
        {
            var trimmedServer = server?.Trim();
            var effectivePort = port ?? DefaultImapPort;
            var effectiveSecurity = security?.Trim() ?? MailboxSecurityModes.ImplicitTls;
            if (string.IsNullOrEmpty(trimmedServer) || trimmedServer.Length > 253 || trimmedServer.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '@' or '?' or '#'))
            {
                problems.Add(new IntakeRuleProblem("SERVER_INVALID", "server"));
            }

            if (effectivePort is < 1 or > 65535)
            {
                problems.Add(new IntakeRuleProblem("PORT_INVALID", "port"));
            }

            if (effectiveSecurity is not (MailboxSecurityModes.ImplicitTls or MailboxSecurityModes.StartTls))
            {
                problems.Add(new IntakeRuleProblem("SECURITY_INVALID", "security"));
            }

            return problems.Count > 0
                ? (null, problems)
                : (new MailboxDetailsValue(MailboxProtocols.Imap, trimmedServer, effectivePort, effectiveSecurity, null), problems);
        }

        if (normalizedProtocol == MailboxProtocols.Graph)
        {
            var mailbox = mailboxAddress?.Trim();
            if (string.IsNullOrEmpty(mailbox) || mailbox.Length > 320 || mailbox.Count(c => c == '@') != 1 || mailbox.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '?' or '#'))
            {
                problems.Add(new IntakeRuleProblem("MAILBOX_INVALID", "mailboxAddress"));
                return (null, problems);
            }

            return (new MailboxDetailsValue(MailboxProtocols.Graph, null, GraphPort, null, mailbox), problems);
        }

        problems.Add(new IntakeRuleProblem("PROTOCOL_INVALID", "protocol"));
        return (null, problems);
    }
}
