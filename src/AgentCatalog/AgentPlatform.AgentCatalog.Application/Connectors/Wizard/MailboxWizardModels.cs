// File: MailboxWizardModels.cs
// The Mailbox connection's DETAILS on the connection wizard's save and approval path (build-email-intake deliverable 1; threat model email-intake.md 5.2; EI-C01, EI-C09):
//   * MailboxDetailsInput: what the Details step sends (protocol, server, port, security, Graph mailbox address). No secret member exists: the IMAP login or the Graph
//     app credential is vault material picked by credential scope NAME (target type Mailbox);
//   * MailboxDetailsRecord: the normalised details written to connectors.MailboxConnectionDetails with the Draft revision in the wizard's ONE transaction. They are
//     revision content: the revision hash the approver signs covers them, so changing the server after submission makes the submission stale;
//   * MailboxDetailsChecker: applies EmailIntake.Domain's MailboxDetailsRules (the same rules as PUT draft/mailbox-details) and maps problems to masked
//     validation details ($.mailbox.<field>, codes only, never a submitted value).
// The Platform API never connects to a mail server: Test and Discover are Runner jobs (POST api/v1/connections/{id}/mailbox-jobs).

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>The mailbox details a wizard save carries (no secret member).</summary>
/// <param name="Protocol">imap or graph.</param>
/// <param name="Server">The IMAP server name (IMAP only).</param>
/// <param name="Port">The IMAP port (993 by default; 143 only with STARTTLS).</param>
/// <param name="Security">implicitTls or startTls (IMAP only).</param>
/// <param name="MailboxAddress">The one mailbox to read (Graph only; an address, not a secret).</param>
/// <param name="Send">build-send-email-step: "This connection can send email" (SMTP server, port, security and the Send as address), or null for a connection that does not send. IMAP only.</param>
public sealed record MailboxDetailsInput(string? Protocol, string? Server, int? Port, string? Security, string? MailboxAddress, MailboxSendInput? Send = null);

/// <summary>The send half of a wizard save: SMTP details of a mailbox connection (no secret member: the login is vault material issued per project link).</summary>
/// <param name="SmtpServer">The SMTP server name.</param>
/// <param name="SmtpPort">The SMTP port (587 STARTTLS by default; 465 TLS; 25 with no security only in Development).</param>
/// <param name="SmtpSecurity">startTls, implicitTls or none.</param>
/// <param name="SendAs">The From address of every message sent through the connection.</param>
public sealed record MailboxSendInput(string? SmtpServer, int? SmtpPort, string? SmtpSecurity, string? SendAs);

/// <summary>Normalised send details, as stored with a revision.</summary>
/// <param name="SmtpServer">The SMTP server name.</param>
/// <param name="SmtpPort">The SMTP port.</param>
/// <param name="SmtpSecurity">startTls, implicitTls or none.</param>
/// <param name="SendAs">The From address.</param>
public sealed record MailboxSendRecord(string SmtpServer, int SmtpPort, string SmtpSecurity, string SendAs);

/// <summary>Normalised mailbox details, as stored with a revision.</summary>
/// <param name="Protocol">imap or graph.</param>
/// <param name="Server">The IMAP server name, or null (Graph).</param>
/// <param name="Port">The port (443 for Graph).</param>
/// <param name="Security">implicitTls or startTls, or null (Graph).</param>
/// <param name="MailboxAddress">The Graph mailbox address, or null (IMAP).</param>
/// <param name="Send">The SMTP send details, or null when the connection cannot send (build-send-email-step).</param>
public sealed record MailboxDetailsRecord(string Protocol, string? Server, int Port, string? Security, string? MailboxAddress, MailboxSendRecord? Send = null);

/// <summary>Checks mailbox details with the one shared rule set.</summary>
public static class MailboxDetailsChecker
{
    /// <summary>Checks a save's details.</summary>
    /// <param name="input">The details, or null.</param>
    /// <returns>The normalised record and no problems, or null and masked problems (DETAILS_REQUIRED when absent).</returns>
    /// <remarks>Steps: absent details are DETAILS_REQUIRED; otherwise apply MailboxDetailsRules and map each problem to $.mailbox.&lt;field&gt; with its stable code.</remarks>
    public static (MailboxDetailsRecord? Details, List<ValidationDetail> Problems) Check(MailboxDetailsInput? input)
    {
        if (input is null)
        {
            return (null, new List<ValidationDetail> { new("DETAILS_REQUIRED", "$.mailbox", "The mailbox details (protocol and server, or the Microsoft 365 mailbox) are required.") });
        }

        var (value, problems) = MailboxDetailsRules.Check(input.Protocol, input.Server, input.Port, input.Security, input.MailboxAddress);
        if (value is null)
        {
            return (null, problems.Select(p => new ValidationDetail(p.Code, "$.mailbox." + p.Field, MessageOf(p.Code))).ToList());
        }

        MailboxSendRecord? send = null;
        if (input.Send is { } requested)
        {
            // build-send-email-step: the send details ride with an IMAP revision only (Microsoft 365 sending is a follow-up) and use the one shared SMTP rules.
            if (value.Protocol != MailboxProtocols.Imap)
            {
                return (null, new List<ValidationDetail> { new("SEND_NOT_AVAILABLE", "$.mailbox.send", "Sending email is available for IMAP mailbox connections only.") });
            }

            var (smtp, smtpProblems) = SmtpDetailsRules.Check(requested.SmtpServer, requested.SmtpPort, requested.SmtpSecurity, requested.SendAs);
            if (smtp is null)
            {
                return (null, smtpProblems.Select(p => new ValidationDetail(p.Code, "$.mailbox.send." + p.Field, SendMessageOf(p.Code))).ToList());
            }

            send = new MailboxSendRecord(smtp.Server, smtp.Port, smtp.Security, smtp.SendAs);
        }

        return (new MailboxDetailsRecord(value.Protocol, value.Server, value.Port, value.Security, value.MailboxAddress, send), new List<ValidationDetail>());
    }

    /// <summary>Re-checks stored details at submit and approval (a row written by the details route or by seeding is held to the same rules).</summary>
    /// <param name="record">The stored details.</param>
    /// <returns>The problems, empty when valid.</returns>
    public static List<ValidationDetail> CheckRecord(MailboxDetailsRecord record) =>
        Check(new MailboxDetailsInput(
            record.Protocol, record.Server, record.Port, record.Security, record.MailboxAddress,
            record.Send is null ? null : new MailboxSendInput(record.Send.SmtpServer, record.Send.SmtpPort, record.Send.SmtpSecurity, record.Send.SendAs))).Problems;

    /// <summary>The fixed plain-language text of an SMTP details code (never a submitted value).</summary>
    private static string SendMessageOf(string code) => code switch
    {
        "SERVER_INVALID" => "The SMTP server must be a host name of 1 to 253 characters with no spaces, slashes or @.",
        "PORT_INVALID" => "The SMTP port must be between 1 and 65535.",
        "SECURITY_INVALID" => "SMTP security must be startTls or implicitTls; none is only possible on port 25 and only in a Development environment.",
        _ => "Send as must be one plain email address such as ap@example.com.",
    };

    /// <summary>The fixed plain-language text of a details code (never a submitted value).</summary>
    private static string MessageOf(string code) => code switch
    {
        "SERVER_INVALID" => "The IMAP server must be a host name of 1 to 253 characters with no spaces, slashes or @.",
        "PORT_INVALID" => "The port must be between 1 and 65535.",
        "SECURITY_INVALID" => "Security must be implicitTls or startTls; there is no plaintext option.",
        "MAILBOX_INVALID" => "The Microsoft 365 mailbox must be one e-mail address.",
        _ => "The protocol must be imap or graph.",
    };
}
