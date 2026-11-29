// File: OutgoingMailRules.cs
// The pure rules of the "Send email" step (build-send-email-step; owner decisions 2026-11-29). Nothing here does I/O. The step puts a message together from text the workflow author wrote and
// from values bindings brought in, so EVERYTHING that becomes a header or an address is checked here before the Runner connects anywhere:
//   * the technical bound (decision 1): To, Cc and Bcc together hold at most 100 addresses, the subject is at most 998 characters after binding and all header text together is bounded. There is no
//     recipient allow-list, domain list, daily limit or cap beyond this;
//   * every address is ONE plain mailbox (local@domain): no display name, no angle brackets, no quotes, no comments, no whitespace, no control character, ASCII only. A list is split on ';' only;
//   * a header value (an address, the subject) is refused when it holds ANY control character (CR, LF, TAB, NUL ...), so a binding can never add a header or split one. The Runner never
//     builds a header by string concatenation: the MIME library is given validated values;
//   * the attachment is at most 10 MB and its display name is sanitised (path parts stripped, control and reserved characters replaced).
// Every refusal is a stable code with a plain message that never repeats a submitted value (an address, a subject or a body can be personal data).

using System.Text;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>The fixed limits of the send step.</summary>
public static class OutgoingMailLimits
{
    /// <summary>Most addresses in To, Cc and Bcc together (the technical sanity bound; not a policy cap).</summary>
    public const int MaxRecipients = 100;

    /// <summary>Longest subject after binding (the RFC 5322 line limit).</summary>
    public const int MaxSubjectChars = 998;

    /// <summary>Most characters of all address and subject header text together.</summary>
    public const int MaxHeaderChars = 16 * 1024;

    /// <summary>Longest single address (RFC 5321: 64 local part, 255 domain; 254 in practice).</summary>
    public const int MaxAddressChars = 254;

    /// <summary>Most characters of the message body after binding.</summary>
    public const int MaxBodyChars = 512 * 1024;

    /// <summary>Largest attachment (10 MB).</summary>
    public const long MaxAttachmentBytes = 10L * 1024 * 1024;

    /// <summary>Longest attachment display name.</summary>
    public const int MaxAttachmentNameChars = 120;
}

/// <summary>The stable codes of a refused send (a code is what a log line, an audit record and the step error carry).</summary>
public static class OutgoingMailCodes
{
    /// <summary>An address is not one plain mailbox.</summary>
    public const string AddressInvalid = "ADDRESS_INVALID";

    /// <summary>A header value (address list, subject, reply-to) holds a control character, for example a line break.</summary>
    public const string HeaderInvalid = "HEADER_INVALID";

    /// <summary>No recipient, or more than the technical bound.</summary>
    public const string RecipientCount = "RECIPIENT_COUNT";

    /// <summary>The subject is empty or too long.</summary>
    public const string SubjectInvalid = "SUBJECT_INVALID";

    /// <summary>The body is too long, or the format is not plain or html.</summary>
    public const string BodyInvalid = "BODY_INVALID";

    /// <summary>The attachment is larger than 10 MB.</summary>
    public const string AttachmentTooLarge = "ATTACHMENT_TOO_LARGE";

    /// <summary>The attachment is not a file of this run (or does not exist).</summary>
    public const string AttachmentNotFound = "ATTACHMENT_NOT_FOUND";

    /// <summary>The project may not send from the connection (no approved link, or the link has no Send permission).</summary>
    public const string SendNotAllowed = "SEND_NOT_ALLOWED";

    /// <summary>The connection is not approved for sending.</summary>
    public const string ConnectionNotSendable = "CONNECTION_NOT_SENDABLE";

    /// <summary>The login is not in the vault yet.</summary>
    public const string LoginNotInVault = "LOGIN_NOT_IN_VAULT";

    /// <summary>The login could not be issued.</summary>
    public const string LoginRefused = "LOGIN_REFUSED";

    /// <summary>A send of this step execution was already started; it is never repeated.</summary>
    public const string AlreadyAttempted = "SEND_ALREADY_ATTEMPTED";

    /// <summary>The mail server refused the message or a recipient.</summary>
    public const string ServerRefused = "SERVER_REFUSED";

    /// <summary>The send record could not be written or read; nothing was sent.</summary>
    public const string RecordUnavailable = "SEND_RECORD_UNAVAILABLE";
}

/// <summary>A problem found while putting a message together.</summary>
/// <param name="Code">The stable code.</param>
/// <param name="Message">A plain message that never repeats a submitted value.</param>
public sealed record OutgoingMailProblem(string Code, string Message);

/// <summary>Address and header rules of the send step.</summary>
public static class OutgoingMailRules
{
    /// <summary>The punctuation allowed in a local part besides letters and digits: dot, hyphen, underscore, plus (tags), equals (bounce and forwarding forms) and apostrophe (O'Brien). The rest of RFC 5322's atom specials (! # $ % & * / ? ^ ` { | } ~) are refused: they are legal but almost never used, and several are shell, URL or SQL metacharacters a downstream system might mishandle.</summary>
    private const string LocalPartSpecials = "._-+='";

    /// <summary>True when the text holds a control character (a C0 or C1 control, DEL, or a Unicode line or paragraph separator): CR and LF included.</summary>
    /// <param name="value">The header text.</param>
    /// <returns>True when it must be refused as a header value.</returns>
    public static bool HasControlCharacter(string value)
    {
        foreach (var c in value)
        {
            if (char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Checks one plain address (addr-spec): a single mailbox.</summary>
    /// <param name="address">The address, already trimmed.</param>
    /// <returns>True when it is exactly one plain, ASCII mailbox.</returns>
    /// <remarks>
    /// Steps:
    /// 1. At most 254 characters, no control character, exactly one '@', ASCII letters, digits and the short safe set in LocalPartSpecials only (no space, quote, angle bracket, comma, colon, parenthesis or backslash).
    /// 2. The local part is 1 to 64 characters, with no leading, trailing or doubled dot.
    /// 3. The domain is 1 to 253 characters of dot-separated labels (letters, digits and hyphen, no label starting or ending with a hyphen, each at most 63), with at least one dot, or a bracketed
    ///    address literal is refused (only host names are accepted).
    /// </remarks>
    public static bool IsValidAddress(string address)
    {
        if (string.IsNullOrEmpty(address) || address.Length > OutgoingMailLimits.MaxAddressChars || HasControlCharacter(address))
        {
            return false;
        }

        var at = address.IndexOf('@');
        if (at <= 0 || at != address.LastIndexOf('@') || at == address.Length - 1)
        {
            return false;
        }

        var local = address[..at];
        var domain = address[(at + 1)..];
        if (local.Length > 64 || local[0] == '.' || local[^1] == '.' || local.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in local)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || LocalPartSpecials.Contains(c)))
            {
                return false;
            }
        }

        if (domain.Length > 253 || !domain.Contains('.'))
        {
            return false;
        }

        foreach (var label in domain.Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Splits and checks an address list written with ';' between addresses.</summary>
    /// <param name="text">The list as written (after binding), or null.</param>
    /// <param name="field">The field's plain name for the message (To, Cc, Bcc, Reply to).</param>
    /// <param name="addresses">The addresses on success (trimmed, in order, empty items ignored).</param>
    /// <param name="problem">The problem on failure.</param>
    /// <returns>True when every item is one valid mailbox and the text holds no control character.</returns>
    /// <remarks>Steps: a control character anywhere is HEADER_INVALID (nothing else is looked at); split on ';', trim, skip empty items; any item that is not one plain mailbox is ADDRESS_INVALID with the item's position (never its value).</remarks>
    public static bool TryParseList(string? text, string field, out List<string> addresses, out OutgoingMailProblem? problem)
    {
        addresses = new List<string>();
        problem = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (HasControlCharacter(text))
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.HeaderInvalid, $"{field} contains a line break or another control character, so it was not sent.");
            return false;
        }

        var position = 0;
        foreach (var item in text.Split(';'))
        {
            var trimmed = item.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            position++;
            if (!IsValidAddress(trimmed))
            {
                problem = new OutgoingMailProblem(OutgoingMailCodes.AddressInvalid, $"{field}: address number {position} is not a single plain email address such as name@example.com.");
                addresses = new List<string>();
                return false;
            }

            addresses.Add(trimmed);
        }

        return true;
    }

    /// <summary>Checks a subject after binding.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="problem">The problem on failure.</param>
    /// <returns>True when it is 1 to 998 characters with no control character.</returns>
    public static bool IsValidSubject(string? subject, out OutgoingMailProblem? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(subject))
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.SubjectInvalid, "The subject is empty.");
            return false;
        }

        if (HasControlCharacter(subject))
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.HeaderInvalid, "The subject contains a line break or another control character, so it was not sent.");
            return false;
        }

        if (subject.Length > OutgoingMailLimits.MaxSubjectChars)
        {
            problem = new OutgoingMailProblem(OutgoingMailCodes.SubjectInvalid, $"The subject is longer than {OutgoingMailLimits.MaxSubjectChars} characters.");
            return false;
        }

        return true;
    }

    /// <summary>Sanitises an attachment display name.</summary>
    /// <param name="raw">The stored name, or null.</param>
    /// <returns>A name safe in a Content-Disposition header: no path part, no control or reserved character, at most 120 characters, never empty.</returns>
    public static string AttachmentName(string? raw)
    {
        var name = AttachmentFileName.Sanitize(raw, 1, null);
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(c is '"' or ';' or ',' or '\\' || char.IsControl(c) ? '_' : c);
        }

        var cleaned = builder.ToString();
        return cleaned.Length == 0 ? "attachment" : cleaned;
    }
}
