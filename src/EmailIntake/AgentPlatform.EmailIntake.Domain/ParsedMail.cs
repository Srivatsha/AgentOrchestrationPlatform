// File: ParsedMail.cs
// The protocol-neutral, library-neutral shape of one parsed message (threat model 5.5). The MailKit adapter produces it from raw MIME (for IMAP and for Graph, which
// both deliver raw MIME, section 5.7); everything after the parser (filters, attachment classification, payload, store) works on this shape only, so no MimeKit type
// crosses into Application or Domain. Every text member is already sanitised (MailTextSanitizer) and capped; attachment bytes are decoded and capped by the parser
// (an over-cap attachment carries no bytes, only its size, so it is refused without being held in memory).

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>One attachment part as the parser decoded it.</summary>
/// <param name="FileName">The decoded sender filename (unsanitised display text is never stored; AttachmentFileName.Sanitize is applied before use), or null.</param>
/// <param name="DeclaredContentType">The sender's declared type (mime/subtype, lower case), or null.</param>
/// <param name="Content">The decoded bytes, or null when the part was larger than the cap (then <paramref name="SizeBytes"/> is a lower bound).</param>
/// <param name="SizeBytes">The decoded size (or the count reached before the cap stopped decoding).</param>
public sealed record ParsedAttachment(string? FileName, string? DeclaredContentType, byte[]? Content, long SizeBytes);

/// <summary>A part the parser recognised and refused without recursing into it (calendar, TNEF, embedded message, signed or encrypted; EI-C28).</summary>
/// <param name="Code">The refusal code (AttachmentRefusalCodes).</param>
/// <param name="FileName">The decoded sender filename, or null.</param>
/// <param name="SizeBytes">The size when known, else 0.</param>
public sealed record RefusedPart(string Code, string? FileName, long SizeBytes);

/// <summary>One parsed message.</summary>
/// <param name="MessageIdHeader">The Message-ID header value (sanitised, at most 998 characters), or null.</param>
/// <param name="FromAddress">The first From mailbox address (sanitised, lower-cased domain), or null.</param>
/// <param name="Subject">The sanitised subject (at most 500 characters).</param>
/// <param name="Date">The Date header, or null.</param>
/// <param name="BodyText">The sanitised body text (at most 32,000 characters).</param>
/// <param name="BodyTruncated">True when the body text was cut.</param>
/// <param name="BodyFromHtml">True when the body came from an HTML-only message (reduced to text, EI-C16).</param>
/// <param name="Attachments">The attachment parts in order.</param>
/// <param name="RefusedParts">The special parts refused without processing.</param>
/// <param name="AuthenticationResults">The Authentication-Results header values, top first (sanitised).</param>
public sealed record ParsedMail(
    string? MessageIdHeader,
    string? FromAddress,
    string Subject,
    DateTimeOffset? Date,
    string BodyText,
    bool BodyTruncated,
    bool BodyFromHtml,
    IReadOnlyList<ParsedAttachment> Attachments,
    IReadOnlyList<RefusedPart> RefusedParts,
    IReadOnlyList<string> AuthenticationResults);

/// <summary>The parser's answer: a parsed message, or a message-level refusal code.</summary>
/// <param name="Mail">The message, or null when refused.</param>
/// <param name="RefusalCode">MIME_TOO_DEEP, MIME_TOO_MANY_PARTS, HEADERS_TOO_LARGE or PARSE_FAILED, or null.</param>
public sealed record MailParseResult(ParsedMail? Mail, string? RefusalCode)
{
    /// <summary>A successful parse.</summary>
    /// <param name="mail">The message.</param>
    /// <returns>The result.</returns>
    public static MailParseResult Ok(ParsedMail mail) => new(mail, null);

    /// <summary>A refusal.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The result.</returns>
    public static MailParseResult Refused(string code) => new(null, code);
}
