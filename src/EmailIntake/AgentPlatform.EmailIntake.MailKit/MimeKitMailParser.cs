// File: MimeKitMailParser.cs
// The MIME parser of email intake (controls EI-C16, EI-C18, EI-C19, EI-C28, EI-C47), built on MimeKit (Lite). It turns raw bytes into the neutral ParsedMail:
//   * caps (MimeLimits, EI-C18): ParserOptions.MaxMimeDepth bounds the parser's own recursion, then a counting walk refuses depth above 8 (MIME_TOO_DEEP) and more than
//     100 entities (MIME_TOO_MANY_PARTS); headers: at most 500 per entity, 16 KiB per header and 256 KiB for the top-level block (HEADERS_TOO_LARGE);
//   * deadline (EI-C47): parsing runs on the thread pool under a 30 s deadline; a parse that does not finish is PARSE_FAILED (the raw input is already capped by the
//     counting download, so memory is bounded too);
//   * the part walker (MailPartWalker, EI-C28): calendar, TNEF (winmail.dat), embedded message/rfc822 and S/MIME parts are recorded as refused parts and never recursed
//     into; multipart/signed keeps its content part and refuses the signature;
//   * body (MailBodyExtractor, EI-C16, EI-C19): the first non-attachment text/plain part is preferred; an HTML-only message is reduced to text by walking MimeKit's
//     HtmlTokenizer: script, style, head and title content is dropped, every attribute (href, src, style) is ignored, nothing is fetched; text parts are decoded
//     through a 1 MiB cap with replacement for unknown or broken charsets;
//   * every header text goes through MailTextSanitizer.
// No exception text from MimeKit is ever returned or logged (it can quote message bytes); only fixed codes.

using System.Text;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using MimeKit;
using MimeKit.Text;

namespace AgentPlatform.EmailIntake.MailKit;

/// <summary>Parses raw MIME with MimeKit under the intake caps.</summary>
public sealed class MimeKitMailParser : IMailParser
{
    private readonly TimeSpan _deadline;

    /// <summary>Creates the parser.</summary>
    /// <param name="deadline">The per-message deadline (IntakeLimits.ParseDeadline when null).</param>
    public MimeKitMailParser(TimeSpan? deadline = null) => _deadline = deadline ?? IntakeLimits.ParseDeadline;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Run Parse on the thread pool; wait at most the deadline (a timeout is PARSE_FAILED; the worker thread finishes on its own over bounded input).
    /// 2. Any parser exception is PARSE_FAILED (no message text kept).
    /// </remarks>
    public async Task<MailParseResult> ParseAsync(byte[] raw, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_deadline);
        try
        {
            return await Task.Run(() => Parse(raw, deadline.Token), deadline.Token).WaitAsync(_deadline, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return MailParseResult.Refused(IntakeReasonCodes.ParseFailed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return MailParseResult.Refused(IntakeReasonCodes.ParseFailed);
        }
    }

    /// <summary>Parses synchronously (the caller applies the deadline).</summary>
    /// <param name="raw">The raw bytes.</param>
    /// <param name="cancellationToken">Cancellation checked by MimeKit while parsing.</param>
    /// <returns>The result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load with ParserOptions (MaxMimeDepth = cap + 2 so a deeper message is detectable but the parser's recursion is bounded).
    /// 2. Header caps on the top-level block.
    /// 3. Walk: count entities and depth, apply per-entity header caps, sort parts into body candidates, attachments and refused special parts.
    /// 4. Body: first text/plain candidate, else first text/html reduced to text; sanitised and capped.
    /// 5. Headers: Message-ID, first From mailbox, subject, date, Authentication-Results (all sanitised).
    /// </remarks>
    internal static MailParseResult Parse(byte[] raw, CancellationToken cancellationToken)
    {
        MimeMessage message;
        try
        {
            var options = ParserOptions.Default.Clone();
            options.MaxMimeDepth = IntakeLimits.MaxMimeDepth + 2;
            options.AllowAddressesWithoutDomain = false;
            options.RespectContentLength = false;
            using var stream = new MemoryStream(raw, writable: false);
            message = MimeMessage.Load(options, stream, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return MailParseResult.Refused(IntakeReasonCodes.ParseFailed);
        }

        if (!HeadersWithinCaps(message.Headers, topLevel: true))
        {
            return MailParseResult.Refused(IntakeReasonCodes.HeadersTooLarge);
        }

        var walk = new PartWalk(cancellationToken);
        if (message.Body is not null)
        {
            var refusal = walk.Visit(message.Body, 1);
            if (refusal is not null)
            {
                return MailParseResult.Refused(refusal);
            }
        }

        var (body, fromHtml) = walk.ExtractBody();
        var bodyText = MailTextSanitizer.Body(body, out var truncated);
        var from = message.From.Mailboxes.FirstOrDefault()?.Address;
        var authResults = message.Headers
            .Where(h => h.Id == HeaderId.AuthenticationResults || string.Equals(h.Field, "Authentication-Results", StringComparison.OrdinalIgnoreCase))
            .Select(h => MailTextSanitizer.Header(h.Value, 2000))
            .ToList();
        DateTimeOffset? date = message.Headers.Contains(HeaderId.Date) ? message.Date : null;
        var mail = new ParsedMail(
            NullIfEmpty(MailTextSanitizer.Header(message.MessageId, 998)),
            NullIfEmpty(NormalizeAddress(MailTextSanitizer.Header(from, 254))),
            MailTextSanitizer.Header(message.Subject, IntakeLimits.MaxSubjectChars),
            date,
            bodyText,
            truncated,
            fromHtml,
            walk.Attachments,
            walk.Refused,
            authResults);
        return MailParseResult.Ok(mail);
    }

    /// <summary>Applies the header caps (EI-C18).</summary>
    /// <param name="headers">The headers.</param>
    /// <param name="topLevel">True for the message's own block (the 256 KiB total applies).</param>
    /// <returns>True when within the caps.</returns>
    internal static bool HeadersWithinCaps(HeaderList headers, bool topLevel)
    {
        if (headers.Count > IntakeLimits.MaxHeaders)
        {
            return false;
        }

        long total = 0;
        foreach (var header in headers)
        {
            var size = (long)header.RawField.Length + header.RawValue.Length;
            if (size > IntakeLimits.MaxSingleHeaderBytes)
            {
                return false;
            }

            total += size;
        }

        return !topLevel || total <= IntakeLimits.MaxHeaderBytes;
    }

    /// <summary>Lower-cases the domain of an address.</summary>
    private static string NormalizeAddress(string address)
    {
        var at = address.LastIndexOf('@');
        return at < 0 ? address : address[..(at + 1)] + address[(at + 1)..].ToLowerInvariant();
    }

    /// <summary>Null for empty.</summary>
    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>The counting part walk (MailPartWalker).</summary>
    private sealed class PartWalk
    {
        private readonly CancellationToken _cancellationToken;
        private readonly List<TextPart> _plain = new();
        private readonly List<TextPart> _html = new();
        private int _entities;

        public PartWalk(CancellationToken cancellationToken) => _cancellationToken = cancellationToken;

        public List<ParsedAttachment> Attachments { get; } = new();

        public List<RefusedPart> Refused { get; } = new();

        /// <summary>Visits one entity.</summary>
        /// <returns>A message-level refusal code, or null.</returns>
        /// <remarks>
        /// Steps:
        /// 1. Count the entity (over 100: MIME_TOO_MANY_PARTS); depth over 8: MIME_TOO_DEEP; per-entity header caps.
        /// 2. message/rfc822: refused EMBEDDED_MESSAGE (not recursed). multipart/encrypted or application/pkcs7-mime: SMIME_NOT_SUPPORTED.
        /// 3. multipart/signed: recurse into the first child only; the signature is refused SMIME_NOT_SUPPORTED. Other multiparts: recurse into every child.
        /// 4. A leaf: calendar, TNEF and signature types are refused; a non-attachment text/plain or text/html is a body candidate; anything else is an attachment.
        /// </remarks>
        public string? Visit(MimeEntity entity, int depth)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _entities++;
            if (_entities > IntakeLimits.MaxMimeParts)
            {
                return IntakeReasonCodes.MimeTooManyParts;
            }

            if (depth > IntakeLimits.MaxMimeDepth)
            {
                return IntakeReasonCodes.MimeTooDeep;
            }

            if (!HeadersWithinCaps(entity.Headers, topLevel: false))
            {
                return IntakeReasonCodes.HeadersTooLarge;
            }

            var type = entity.ContentType.MimeType.ToLowerInvariant();
            var fileName = FileNameOf(entity);
            switch (entity)
            {
                case MessagePart:
                    Refused.Add(new RefusedPart(AttachmentRefusalCodes.EmbeddedMessage, fileName, 0));
                    return null;
                case Multipart multipart when type == "multipart/encrypted":
                    Refused.Add(new RefusedPart(AttachmentRefusalCodes.SmimeNotSupported, fileName, 0));
                    return null;
                case Multipart multipart when type == "multipart/signed":
                    for (var i = 0; i < multipart.Count; i++)
                    {
                        if (i == 0)
                        {
                            var refusal = Visit(multipart[i], depth + 1);
                            if (refusal is not null)
                            {
                                return refusal;
                            }
                        }
                        else
                        {
                            _entities++;
                            Refused.Add(new RefusedPart(AttachmentRefusalCodes.SmimeNotSupported, FileNameOf(multipart[i]), 0));
                        }
                    }

                    return null;
                case Multipart multipart:
                    foreach (var child in multipart)
                    {
                        var refusal = Visit(child, depth + 1);
                        if (refusal is not null)
                        {
                            return refusal;
                        }
                    }

                    return null;
                case MimePart part:
                    VisitLeaf(part, type, fileName);
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>Sorts one leaf part.</summary>
        private void VisitLeaf(MimePart part, string type, string? fileName)
        {
            if (type is "text/calendar" or "application/ics")
            {
                Refused.Add(new RefusedPart(AttachmentRefusalCodes.CalendarIgnored, fileName, 0));
                return;
            }

            if (type is "application/ms-tnef" or "application/vnd.ms-tnef" || string.Equals(fileName, "winmail.dat", StringComparison.OrdinalIgnoreCase))
            {
                Refused.Add(new RefusedPart(AttachmentRefusalCodes.TnefNotSupported, fileName, 0));
                return;
            }

            if (type is "application/pkcs7-signature" or "application/x-pkcs7-signature" or "application/pkcs7-mime" or "application/x-pkcs7-mime" or "application/pgp-signature" or "application/pgp-encrypted")
            {
                Refused.Add(new RefusedPart(AttachmentRefusalCodes.SmimeNotSupported, fileName, 0));
                return;
            }

            if (part is TextPart text && !part.IsAttachment && fileName is null && (type == "text/plain" || type == "text/html"))
            {
                (type == "text/plain" ? _plain : _html).Add(text);
                return;
            }

            var (content, size) = DecodeCapped(part, IntakeLimits.MaxAttachmentBytes);
            Attachments.Add(new ParsedAttachment(fileName, type, content, size));
        }

        /// <summary>Picks and decodes the body (EI-C16).</summary>
        /// <returns>The text and whether it came from HTML.</returns>
        public (string Text, bool FromHtml) ExtractBody()
        {
            if (_plain.Count > 0)
            {
                return (DecodeText(_plain[0]), false);
            }

            if (_html.Count > 0)
            {
                return (HtmlReducer.ToText(DecodeText(_html[0])), true);
            }

            return (string.Empty, false);
        }

        /// <summary>The decoded filename of an entity (RFC 2231 and encoded-words decoded by MimeKit), or null.</summary>
        private static string? FileNameOf(MimeEntity entity)
        {
            try
            {
                var name = entity.ContentDisposition?.FileName ?? entity.ContentType.Name;
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Decodes a part's content through a cap.</summary>
        /// <returns>The bytes (null when over the cap) and the size (cap + 1 when over).</returns>
        private (byte[]? Content, long Size) DecodeCapped(MimePart part, long cap)
        {
            if (part.Content is null)
            {
                return (Array.Empty<byte>(), 0);
            }

            using var capped = new CappedMemoryStream(cap);
            try
            {
                part.Content.DecodeTo(capped, _cancellationToken);
            }
            catch (CappedMemoryStream.CapExceededException)
            {
                return (null, cap + 1);
            }

            return (capped.ToArray(), capped.Length);
        }

        /// <summary>Decodes a text part through the 1 MiB cap with a replacement fallback for its charset.</summary>
        private string DecodeText(TextPart part)
        {
            if (part.Content is null)
            {
                return string.Empty;
            }

            using var capped = new CappedMemoryStream(IntakeLimits.MaxTextPartBytes, truncate: true);
            part.Content.DecodeTo(capped, _cancellationToken);
            var encoding = ResolveEncoding(part.ContentType);
            return encoding.GetString(capped.GetBuffer(), 0, (int)capped.Length);
        }

        /// <summary>A replacement-fallback encoding for a charset name (UTF-8 when unknown).</summary>
        private static Encoding ResolveEncoding(ContentType contentType)
        {
            Encoding baseEncoding;
            try
            {
                baseEncoding = contentType.CharsetEncoding ?? Encoding.UTF8;
            }
            catch (Exception)
            {
                baseEncoding = Encoding.UTF8;
            }

            try
            {
                return Encoding.GetEncoding(baseEncoding.CodePage, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
            }
            catch (Exception)
            {
                return new UTF8Encoding(false, false);
            }
        }
    }
}

/// <summary>Reduces HTML to plain text without rendering anything (EI-C16).</summary>
internal static class HtmlReducer
{
    private static readonly HashSet<string> Dropped = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "head", "title", "noscript", "template", "svg", "object", "iframe" };
    private static readonly HashSet<string> Breaks = new(StringComparer.OrdinalIgnoreCase) { "br", "p", "div", "tr", "li", "h1", "h2", "h3", "h4", "h5", "h6", "table", "blockquote", "pre", "hr" };

    /// <summary>Converts HTML to text.</summary>
    /// <param name="html">The HTML.</param>
    /// <returns>The visible text (attributes, scripts, styles and URLs discarded).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Tokenise with MimeKit's HtmlTokenizer (no DOM, no network, no CSS).
    /// 2. Track a depth of "dropped" elements; data inside them is ignored. Script data tokens are always ignored.
    /// 3. Block tags emit a line break; data tokens emit their decoded text. Every attribute of every tag is ignored, so href and src values never appear.
    /// </remarks>
    public static string ToText(string html)
    {
        var builder = new StringBuilder(Math.Min(html.Length, IntakeLimits.MaxBodyChars * 2));
        using var reader = new StringReader(html);
        var tokenizer = new HtmlTokenizer(reader);
        var dropDepth = 0;
        while (tokenizer.ReadNextToken(out var token))
        {
            switch (token)
            {
                case HtmlTagToken tag:
                    if (Dropped.Contains(tag.Name))
                    {
                        if (tag.IsEndTag)
                        {
                            dropDepth = Math.Max(0, dropDepth - 1);
                        }
                        else if (!tag.IsEmptyElement)
                        {
                            dropDepth++;
                        }
                    }
                    else if (Breaks.Contains(tag.Name) && dropDepth == 0)
                    {
                        builder.Append('\n');
                    }

                    break;
                case HtmlScriptDataToken:
                    break;
                case HtmlDataToken data when dropDepth == 0 && token.Kind == HtmlTokenKind.Data:
                    builder.Append(data.Data);
                    break;
            }

            if (builder.Length > IntakeLimits.MaxBodyChars * 2)
            {
                break;
            }
        }

        return builder.ToString();
    }
}

/// <summary>A memory stream that refuses (or silently truncates) writes past a cap, so decoding never holds more than the cap.</summary>
internal sealed class CappedMemoryStream : MemoryStream
{
    private readonly long _cap;
    private readonly bool _truncate;

    /// <summary>Creates the stream.</summary>
    /// <param name="cap">The cap.</param>
    /// <param name="truncate">True to drop bytes past the cap; false to throw CapExceededException.</param>
    public CappedMemoryStream(long cap, bool truncate = false)
    {
        _cap = cap;
        _truncate = truncate;
    }

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <inheritdoc/>
    /// <remarks>Steps: when the write would pass the cap, either keep only what fits (truncate) or throw.</remarks>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var room = _cap - Length;
        if (buffer.Length > room)
        {
            if (!_truncate)
            {
                throw new CapExceededException();
            }

            if (room > 0)
            {
                WriteCore(buffer[..(int)room]);
            }

            return;
        }

        WriteCore(buffer);
    }

    /// <summary>Writes through MemoryStream's array overload, which never calls back into the span overload (no recursion).</summary>
    /// <param name="buffer">The bytes.</param>
    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        var array = buffer.ToArray();
        base.Write(array, 0, array.Length);
    }

    /// <inheritdoc/>
    public override void WriteByte(byte value) => Write(new[] { value }, 0, 1);

    /// <inheritdoc/>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    /// <summary>Thrown when a write would pass the cap.</summary>
    internal sealed class CapExceededException : IOException
    {
        /// <summary>Creates the exception.</summary>
        public CapExceededException()
            : base("The decoded content exceeded its cap.")
        {
        }
    }
}
