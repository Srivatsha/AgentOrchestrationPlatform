// File: OutgoingMailComposer.cs
// Puts one outgoing message together from the step's already-bound properties (build-send-email-step), applying every rule of OutgoingMailRules and the HTML sanitiser. The result is a
// VALIDATED OutgoingMail the MIME adapter turns into a message; the adapter never sees raw author text, and no header is ever built here by string concatenation.
//   * From is the connection's approved "Send as" address, never a workflow property;
//   * To, Cc, Bcc, Reply-To are address lists written with ';' (Reply-To holds at most one address); together To, Cc and Bcc hold 1 to 100 addresses;
//   * the subject is 1 to 998 characters, no control character; the body is bounded; the format is plain or html;
//   * an html body is sanitised (MailHtmlSanitizer) and a plain-text alternative is ALWAYS generated; a plain body is sent as text only;
//   * the attachment (when any) is already read from the run's own file by the caller: size is re-checked here and the display name is sanitised.
// Pure and deterministic; every refusal is an OutgoingMailProblem with a code and a plain message that never repeats a value.

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>The file attached to a message (already read from the run's own artifact).</summary>
/// <param name="FileName">The display name (sanitised by the composer).</param>
/// <param name="ContentType">The media type, such as application/pdf or text/csv.</param>
/// <param name="Content">The bytes (at most 10 MB).</param>
public sealed record OutgoingAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>A validated message, ready for the MIME adapter.</summary>
/// <param name="From">The approved "Send as" address.</param>
/// <param name="To">The To addresses.</param>
/// <param name="Cc">The Cc addresses.</param>
/// <param name="Bcc">The Bcc addresses (never written into a header).</param>
/// <param name="ReplyTo">The Reply-To address, or null.</param>
/// <param name="Subject">The subject.</param>
/// <param name="TextBody">The plain text part (always present).</param>
/// <param name="HtmlBody">The sanitised HTML part, or null for a plain message.</param>
/// <param name="Attachment">The attachment, or null.</param>
public sealed record OutgoingMail(
    string From, IReadOnlyList<string> To, IReadOnlyList<string> Cc, IReadOnlyList<string> Bcc, string? ReplyTo, string Subject, string TextBody, string? HtmlBody, OutgoingAttachment? Attachment)
{
    /// <summary>The number of recipients (To, Cc and Bcc together).</summary>
    public int RecipientCount => To.Count + Cc.Count + Bcc.Count;
}

/// <summary>The raw (bound) properties of a send step.</summary>
/// <param name="From">The connection's approved Send as address.</param>
/// <param name="To">The To list.</param>
/// <param name="Cc">The Cc list, or null.</param>
/// <param name="Bcc">The Bcc list, or null.</param>
/// <param name="ReplyTo">The Reply-To address, or null.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Body">The message text or HTML.</param>
/// <param name="Format">plain or html (null or empty means plain).</param>
public sealed record OutgoingMailDraft(string From, string? To, string? Cc, string? Bcc, string? ReplyTo, string? Subject, string? Body, string? Format);

/// <summary>Composes and validates an outgoing message.</summary>
public static class OutgoingMailComposer
{
    /// <summary>The format value for a plain text message.</summary>
    public const string FormatPlain = "plain";

    /// <summary>The format value for an HTML message.</summary>
    public const string FormatHtml = "html";

    /// <summary>Composes the message.</summary>
    /// <param name="draft">The bound properties.</param>
    /// <param name="attachment">The attachment already read from the run's own file, or null.</param>
    /// <param name="mail">The message on success.</param>
    /// <param name="problem">The first problem on failure.</param>
    /// <returns>True when the message is valid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The From address (the connection's) must be a valid mailbox; the format must be plain or html.
    /// 2. Parse To, Cc and Bcc (control character: HEADER_INVALID; bad item: ADDRESS_INVALID); Reply-To is one address; 1 to 100 recipients in total.
    /// 3. The subject must be valid (1 to 998 characters, no control character); all header text together is within the bound.
    /// 4. The body is at most 512 K characters. Plain: line endings folded to LF. Html: sanitised, and the plain-text alternative derived from the sanitised form.
    /// 5. An attachment over 10 MB is ATTACHMENT_TOO_LARGE; its name is sanitised.
    /// </remarks>
    public static bool TryCompose(OutgoingMailDraft draft, OutgoingAttachment? attachment, out OutgoingMail? mail, out OutgoingMailProblem? problem)
    {
        mail = null;
        if (!OutgoingMailRules.IsValidAddress(draft.From))
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.AddressInvalid, "The connection's Send as address is not valid.");
            return false;
        }

        var format = string.IsNullOrWhiteSpace(draft.Format) ? FormatPlain : draft.Format.Trim().ToLowerInvariant();
        if (format is not (FormatPlain or FormatHtml))
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.BodyInvalid, "Format must be plain or html.");
            return false;
        }

        if (!OutgoingMailRules.TryParseList(draft.To, "To", out var to, out problem)
            || !OutgoingMailRules.TryParseList(draft.Cc, "Cc", out var cc, out problem)
            || !OutgoingMailRules.TryParseList(draft.Bcc, "Bcc", out var bcc, out problem)
            || !OutgoingMailRules.TryParseList(draft.ReplyTo, "Reply to", out var replyTo, out problem))
        {
            return false;
        }

        if (replyTo.Count > 1)
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.AddressInvalid, "Reply to takes one email address.");
            return false;
        }

        var total = to.Count + cc.Count + bcc.Count;
        if (to.Count == 0 || total > OutgoingMailLimits.MaxRecipients)
        {
            problem = new OutgoingMailProblem(
                OutgoingMailCodes.RecipientCount,
                to.Count == 0 ? "The message has no To address." : $"The message has {total} recipients; at most {OutgoingMailLimits.MaxRecipients} addresses in To, Cc and Bcc together are allowed.");
            return false;
        }

        if (!OutgoingMailRules.IsValidSubject(draft.Subject, out problem))
        {
            return false;
        }

        var headerChars = draft.Subject!.Length + to.Sum(a => a.Length + 2) + cc.Sum(a => a.Length + 2) + bcc.Sum(a => a.Length + 2) + draft.From.Length + (replyTo.Count == 1 ? replyTo[0].Length : 0);
        if (headerChars > OutgoingMailLimits.MaxHeaderChars)
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.HeaderInvalid, "The addresses and subject together are too long.");
            return false;
        }

        var body = draft.Body ?? string.Empty;
        if (body.Length > OutgoingMailLimits.MaxBodyChars)
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.BodyInvalid, $"The message is longer than {OutgoingMailLimits.MaxBodyChars:N0} characters.");
            return false;
        }

        if (attachment is not null && attachment.Content.LongLength > OutgoingMailLimits.MaxAttachmentBytes)
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.AttachmentTooLarge, "The attachment is larger than 10 MB.");
            return false;
        }

        string text;
        string? html = null;
        if (format == FormatHtml)
        {
            html = MailHtmlSanitizer.Sanitize(body);
            text = MailHtmlSanitizer.ToPlainText(html);
        }
        else
        {
            text = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }

        var safeAttachment = attachment is null
            ? null
            : attachment with { FileName = OutgoingMailRules.AttachmentName(attachment.FileName), ContentType = SafeContentType(attachment.ContentType) };
        mail = new OutgoingMail(draft.From, to, cc, bcc, replyTo.Count == 1 ? replyTo[0] : null, draft.Subject!.Trim(), text, html, safeAttachment);
        problem = null;
        return true;
    }

    /// <summary>Narrows a stored media type to a plain type/subtype, else application/octet-stream.</summary>
    /// <param name="contentType">The stored type.</param>
    /// <returns>A type/subtype made of letters, digits and "+-.", at most 100 characters.</returns>
    private static string SafeContentType(string? contentType)
    {
        var value = contentType?.Split(';')[0].Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value) || value.Length > 100 || value.Count(c => c == '/') != 1 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '+' or '-' or '.'))
        {
            return "application/octet-stream";
        }

        return value;
    }
}
