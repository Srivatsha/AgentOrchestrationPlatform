// File: RunUrlQueryRemover.cs
// build-asset-secrets: removes query strings, fragments and userinfo from web addresses in step payloads.
// Capability URLs and keys travel in query strings (?sig=, ?appid=, Slack webhook links); the redactor
// only partly hides them, so any absolute http or https address keeps its scheme, host, port and path and
// loses everything after: "https://host/path?x=1#frag" becomes "https://host/path?[query removed]".
// A "user:pass@" before the host is dropped too.
//
// Works on every string of a JSON payload (the shared JsonStringRewriter, so JSON held in strings is
// covered) and on plain text, and finds addresses embedded in longer text ("call https://x/y?sig=abc now").
// ReDoS-safe: a single hand-written left-to-right scan, no regular expression, so time is linear in the
// text length. Fail closed: any exception returns null.
//
// What ends an address while scanning: whitespace, control characters, a double or single quote, backtick,
// angle brackets and a backslash that starts a JSON string escape which ends text (backslash then a quote, n, r,
// t, b or f, or a backslash at the very end). Any other backslash stays part of the address, so "https://h/p\?sig=1"
// (a JSON-escaped question mark), an escaped ampersand (backslash, u0026) and "\/" (an escaped slash) cannot hide a query.
// A question mark or hash may also be written as the JSON escapes backslash-u003f / backslash-u0023 (any hex case); those start the query too.
// The scheme separator may itself be written "://" or ":\/\/". Everything else, including ")" and ",", stays part
// of the address, which can swallow a trailing punctuation mark after a query but can never leave query text behind.

using System.Text;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Removes query strings, fragments and userinfo from web addresses in payload text.</summary>
public static class RunUrlQueryRemover
{
    /// <summary>What replaces a removed query string and fragment.</summary>
    public const string QueryMarker = "?[query removed]";

    /// <summary>
    /// Removes the query, fragment and userinfo of every http or https address in a payload.
    /// </summary>
    /// <param name="payload">A payload or message, or null.</param>
    /// <returns>The cleaned text; null when it could not be processed (withhold). Null or empty input is returned unchanged.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Rewrite the payload with the shared JSON-aware rewriter, applying <see cref="StripText"/> to every string.
    /// 2. Any exception returns null.
    /// </remarks>
    public static string? Strip(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return payload;
        }

        try
        {
            return JsonStringRewriter.Rewrite(payload, StripText, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Cleans every web address inside one plain string.
    /// </summary>
    /// <param name="text">The string.</param>
    /// <returns>The string with each address reduced to scheme, host, port and path.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Scan left to right for "http" (case-insensitive) followed by an optional "s" and "://".
    /// 2. The address runs to the next terminator (see this file's header).
    /// 3. Split it into authority (up to the first '/', '?' or '#'), path (up to the first '?' or '#') and the rest.
    ///    Drop everything up to the last '@' of the authority; keep the path; if there was a rest, append the marker.
    /// 4. An address that already ends in the marker is left as it is (so running this twice is the same as once).
    /// 5. Continue after the address, so each character is visited once.
    /// </remarks>
    internal static string StripText(string text)
    {
        if (text.Length < 8)
        {
            return text;
        }

        StringBuilder? result = null;
        var copiedUpTo = 0;
        var i = 0;
        while (i < text.Length)
        {
            var start = text.IndexOf("http", i, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                break;
            }

            var schemeEnd = start + 4;
            if (schemeEnd < text.Length && (text[schemeEnd] == 's' || text[schemeEnd] == 'S'))
            {
                schemeEnd++;
            }

            var separatorLength = 0;
            if (schemeEnd + 3 <= text.Length && string.CompareOrdinal(text, schemeEnd, "://", 0, 3) == 0)
            {
                separatorLength = 3;
            }
            else if (schemeEnd + 5 <= text.Length && string.CompareOrdinal(text, schemeEnd, @":\/\/", 0, 5) == 0)
            {
                separatorLength = 5;
            }

            if (separatorLength == 0)
            {
                i = start + 4;
                continue;
            }

            var bodyStart = schemeEnd + separatorLength;
            var end = bodyStart;
            while (end < text.Length && !IsTerminator(text, end))
            {
                end++;
            }

            var authorityEnd = bodyStart;
            while (authorityEnd < end && text[authorityEnd] != '/' && !IsQueryStart(text, authorityEnd))
            {
                authorityEnd++;
            }

            var pathEnd = authorityEnd;
            while (pathEnd < end && !IsQueryStart(text, pathEnd))
            {
                pathEnd++;
            }

            // Idempotence: an address already reduced ("...path?[query removed]") has a space inside the marker, so
            // the scan above stopped in the middle of it. Step over the marker; only text glued to it counts as a
            // real query, so a second pass changes nothing and a literal marker cannot hide a query after it.
            var markerAt = pathEnd < text.Length && string.CompareOrdinal(text, pathEnd, QueryMarker, 0, QueryMarker.Length) == 0;
            var alreadyMarked = false;
            if (markerAt)
            {
                var afterMarker = pathEnd + QueryMarker.Length;
                end = afterMarker;
                while (end < text.Length && !IsTerminator(text, end))
                {
                    end++;
                }

                alreadyMarked = end == afterMarker;
            }

            var authorityStart = bodyStart;
            var at = authorityEnd > bodyStart ? text.LastIndexOf('@', authorityEnd - 1, authorityEnd - bodyStart) : -1;
            if (at >= bodyStart)
            {
                authorityStart = at + 1;
            }

            var hasRest = pathEnd < end;
            if (authorityStart != bodyStart || (hasRest && !alreadyMarked))
            {
                result ??= new StringBuilder(text.Length);
                result.Append(text, copiedUpTo, bodyStart - copiedUpTo);
                result.Append(text, authorityStart, pathEnd - authorityStart);
                if (hasRest)
                {
                    result.Append(QueryMarker);
                }

                copiedUpTo = end;
            }

            i = end > start ? end : start + 4;
        }

        if (result is null)
        {
            return text;
        }

        result.Append(text, copiedUpTo, text.Length - copiedUpTo);
        return result.ToString();
    }

    /// <summary>True when a query or fragment starts at <paramref name="index"/>: a question mark or hash, or the JSON escapes of them (backslash, u003f, any case, or backslash, u0023).</summary>
    /// <param name="text">The text being scanned.</param>
    /// <param name="index">The position to test.</param>
    private static bool IsQueryStart(string text, int index)
    {
        var c = text[index];
        if (c is '?' or '#')
        {
            return true;
        }

        return c == '\\' && index + 6 <= text.Length
            && (string.Compare(text, index, "\\u003f", 0, 6, StringComparison.OrdinalIgnoreCase) == 0
                || string.Compare(text, index, "\\u0023", 0, 6, StringComparison.OrdinalIgnoreCase) == 0);
    }

    /// <summary>True when the character at <paramref name="index"/> ends a web address while scanning.</summary>
    /// <param name="text">The text being scanned.</param>
    /// <param name="index">The position of the character.</param>
    /// <remarks>A backslash ends the address only when it starts a JSON string escape that ends text (see this file's header); otherwise it belongs to the address.</remarks>
    private static bool IsTerminator(string text, int index)
    {
        var c = text[index];
        if (c == '\\')
        {
            return index + 1 >= text.Length || text[index + 1] is '"' or '\'' or 'n' or 'r' or 't' or 'b' or 'f';
        }

        return char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\'' or '`' or '<' or '>';
    }
}
