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
public sealed record MailboxDetailsInput(string? Protocol, string? Server, int? Port, string? Security, string? MailboxAddress);

/// <summary>Normalised mailbox details, as stored with a revision.</summary>
/// <param name="Protocol">imap or graph.</param>
/// <param name="Server">The IMAP server name, or null (Graph).</param>
/// <param name="Port">The port (443 for Graph).</param>
/// <param name="Security">implicitTls or startTls, or null (Graph).</param>
/// <param name="MailboxAddress">The Graph mailbox address, or null (IMAP).</param>
public sealed record MailboxDetailsRecord(string Protocol, string? Server, int Port, string? Security, string? MailboxAddress);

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

        return (new MailboxDetailsRecord(value.Protocol, value.Server, value.Port, value.Security, value.MailboxAddress), new List<ValidationDetail>());
    }

    /// <summary>Re-checks stored details at submit and approval (a row written by the details route or by seeding is held to the same rules).</summary>
    /// <param name="record">The stored details.</param>
    /// <returns>The problems, empty when valid.</returns>
    public static List<ValidationDetail> CheckRecord(MailboxDetailsRecord record) =>
        Check(new MailboxDetailsInput(record.Protocol, record.Server, record.Port, record.Security, record.MailboxAddress)).Problems;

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
