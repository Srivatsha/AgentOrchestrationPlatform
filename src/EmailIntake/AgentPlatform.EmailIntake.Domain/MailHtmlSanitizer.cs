// File: MailHtmlSanitizer.cs
// The hand-written allow-list sanitiser for the HTML body of the "Send email" step (build-send-email-step, owner decision 3 of 2026-11-29; no new library). The author's template
// HTML is REBUILT, never filtered in place: the input is tokenised into text, comments and tags, and only constructed output is written.
//   * Allowed tags (no attribute except where stated): p br div span b strong i em u s ul ol li blockquote pre code hr h1 to h6 table thead tbody tr td th and a (href only).
//   * href is kept only when, after entity decoding and with whitespace and control characters removed, it starts with http://, https:// or mailto: (case-insensitive). javascript:, data:,
//     vbscript:, file: and every relative or scheme-less value drop the attribute (the link text stays).
//   * Every other attribute is dropped, so an event handler (onclick, onerror ...), style, class and id cannot survive.
//   * script, style, iframe, object, embed, form, input, button, select, textarea, link, meta, base, svg, math, template, noscript, frame, frameset, applet, head, title and xml: the tag AND
//     everything up to its closing tag are removed. Any other unknown tag is dropped and its text content is kept.
//   * Comments, processing instructions, CDATA, doctype and conditional comments are removed. Text is re-encoded: '<' and '>' become entities, '&' stays only as a well-formed entity.
//   * An unclosed tag at the end of the text is removed with everything after it (it could be a half-written attribute), and nesting is bounded (depth 64) so a hostile template cannot build a
//     pathological document. Output tags are re-balanced: an end tag with no open match is dropped, and every still-open tag is closed.
// Bindings are NOT handled here: the orchestrator HTML-encodes each inserted value before this sanitiser sees the text, so a value can never form a tag. This class is pure and deterministic.

using System.Net;
using System.Text;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>Sanitises an author's HTML mail body and derives its plain-text alternative.</summary>
public static class MailHtmlSanitizer
{
    private const int MaxDepth = 64;

    private static readonly HashSet<string> AllowedTags = new(StringComparer.Ordinal)
    {
        "p", "br", "div", "span", "b", "strong", "i", "em", "u", "s", "ul", "ol", "li", "blockquote", "pre", "code", "hr",
        "h1", "h2", "h3", "h4", "h5", "h6", "table", "thead", "tbody", "tr", "td", "th", "a",
    };

    private static readonly HashSet<string> VoidTags = new(StringComparer.Ordinal) { "br", "hr" };

    private static readonly HashSet<string> DropWithContent = new(StringComparer.Ordinal)
    {
        "script", "style", "iframe", "object", "embed", "form", "input", "button", "select", "textarea", "link", "meta", "base", "svg", "math",
        "template", "noscript", "frame", "frameset", "applet", "head", "title", "xml", "audio", "video", "canvas", "map", "dialog",
    };

    /// <summary>Elements that have no content and no end tag: dropped on their own, so the text after them survives.</summary>
    private static readonly HashSet<string> DropVoid = new(StringComparer.Ordinal) { "input", "link", "meta", "base", "embed", "frame" };

    /// <summary>Sanitises an HTML body.</summary>
    /// <param name="html">The author's HTML after bindings were inserted (encoded), or null.</param>
    /// <returns>Safe HTML built only from allow-listed tags; empty for null or empty input.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the text. "&lt;!--" starts a comment skipped to "--&gt;" (an unterminated comment drops the rest). "&lt;!" and "&lt;?" constructs are skipped to the next ">".
    /// 2. A "&lt;" followed by a letter or "/" and a letter starts a tag: parse the name and the attributes (quoted or not) to the closing ">"; no closing ">" drops the rest of the input.
    /// 3. A tag in the drop-with-content list skips to its matching end tag (or the end of the input). An allow-listed tag is written with only its allowed attributes; an end tag closes the
    ///    nearest open match (an unmatched one is dropped); any other tag is dropped and its text kept.
    /// 4. A "&lt;" that does not start a tag is text. Text is written with '&lt;' and '&gt;' encoded and a bare '&amp;' encoded; a well-formed entity is kept.
    /// 5. Close every tag still open.
    /// </remarks>
    public static string Sanitize(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return string.Empty;
        }

        var output = new StringBuilder(html.Length);
        var open = new Stack<string>();
        var i = 0;
        while (i < html.Length)
        {
            var c = html[i];
            if (c != '<')
            {
                AppendTextChar(output, html, ref i);
                continue;
            }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }

                i = end + 3;
                continue;
            }

            if (i + 1 < html.Length && html[i + 1] is '!' or '?')
            {
                var end = html.IndexOf('>', i + 2);
                if (end < 0)
                {
                    break;
                }

                i = end + 1;
                continue;
            }

            var closing = i + 1 < html.Length && html[i + 1] == '/';
            var nameStart = i + (closing ? 2 : 1);
            if (nameStart >= html.Length || !char.IsAsciiLetter(html[nameStart]))
            {
                output.Append("&lt;");
                i++;
                continue;
            }

            var nameEnd = nameStart;
            while (nameEnd < html.Length && (char.IsAsciiLetterOrDigit(html[nameEnd]) || html[nameEnd] is '-' or ':'))
            {
                nameEnd++;
            }

            var name = html[nameStart..nameEnd].ToLowerInvariant();
            if (!TryReadTagEnd(html, nameEnd, out var attributes, out var tagEnd, out var selfClosing))
            {
                break;
            }

            i = tagEnd;
            if (DropWithContent.Contains(name))
            {
                if (!closing && !selfClosing && !DropVoid.Contains(name))
                {
                    i = SkipToEndTag(html, i, name);
                }

                continue;
            }

            if (!AllowedTags.Contains(name))
            {
                continue;
            }

            if (closing)
            {
                CloseTag(output, open, name);
                continue;
            }

            if (open.Count >= MaxDepth && !VoidTags.Contains(name))
            {
                continue;
            }

            output.Append('<').Append(name);
            if (name == "a" && SafeHref(attributes) is { } href)
            {
                output.Append(" href=\"").Append(WebUtility.HtmlEncode(href)).Append('"');
            }

            output.Append('>');
            if (!VoidTags.Contains(name))
            {
                open.Push(name);
            }
        }

        while (open.Count > 0)
        {
            output.Append("</").Append(open.Pop()).Append('>');
        }

        return output.ToString();
    }

    /// <summary>Derives the plain-text alternative of SANITISED html.</summary>
    /// <param name="sanitizedHtml">The output of <see cref="Sanitize"/>.</param>
    /// <returns>Plain text: block ends become line breaks, a link becomes "text (url)", tags are removed, entities decoded, runs of blank lines folded.</returns>
    public static string ToPlainText(string sanitizedHtml)
    {
        var text = new StringBuilder(sanitizedHtml.Length);
        var pendingHref = new Stack<string?>();
        var i = 0;
        while (i < sanitizedHtml.Length)
        {
            if (sanitizedHtml[i] != '<')
            {
                text.Append(sanitizedHtml[i]);
                i++;
                continue;
            }

            var end = sanitizedHtml.IndexOf('>', i);
            if (end < 0)
            {
                break;
            }

            var tag = sanitizedHtml[(i + 1)..end];
            var closing = tag.StartsWith('/');
            var name = (closing ? tag[1..] : tag).Split(' ')[0];
            if (name == "a" && !closing)
            {
                var marker = tag.IndexOf("href=\"", StringComparison.Ordinal);
                pendingHref.Push(marker < 0 ? null : tag[(marker + 6)..tag.LastIndexOf('"')]);
            }
            else if (name == "a" && pendingHref.Count > 0 && pendingHref.Pop() is { } href)
            {
                text.Append(" (").Append(WebUtility.HtmlDecode(href)).Append(')');
            }
            else if (name is "br" or "hr")
            {
                text.Append('\n');
            }
            else if (closing && name is "p" or "div" or "li" or "tr" or "blockquote" or "pre" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "ul" or "ol" or "table")
            {
                text.Append('\n');
            }
            else if (!closing && name == "li")
            {
                text.Append("- ");
            }
            else if (closing && name is "td" or "th")
            {
                text.Append('\t');
            }

            i = end + 1;
        }

        var decoded = WebUtility.HtmlDecode(text.ToString()).Replace("\r", string.Empty, StringComparison.Ordinal);
        var lines = decoded.Split('\n').Select(l => l.TrimEnd()).ToList();
        var result = new StringBuilder();
        var blank = 0;
        foreach (var line in lines)
        {
            blank = line.Length == 0 ? blank + 1 : 0;
            if (blank <= 1)
            {
                result.Append(line).Append('\n');
            }
        }

        return result.ToString().Trim('\n', ' ') + "\n";
    }

    /// <summary>Appends one text character (or one well-formed entity) with HTML-significant characters encoded.</summary>
    private static void AppendTextChar(StringBuilder output, string html, ref int i)
    {
        var c = html[i];
        if (c == '>')
        {
            output.Append("&gt;");
        }
        else if (c == '&')
        {
            var semicolon = html.IndexOf(';', i + 1, Math.Min(12, html.Length - i - 1));
            var entity = semicolon > i + 1 ? html[(i + 1)..semicolon] : null;
            if (entity is not null && entity.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '#') && (entity[0] != '#' || entity.Length > 1))
            {
                output.Append(html, i, semicolon - i + 1);
                i = semicolon + 1;
                return;
            }

            output.Append("&amp;");
        }
        else if (char.IsControl(c) && c is not ('\n' or '\t' or '\r'))
        {
            // dropped: a control character in text has no meaning in a mail body
        }
        else
        {
            output.Append(c);
        }

        i++;
    }

    /// <summary>Reads the attributes of a tag to its closing '&gt;' (quoted values may hold '&gt;').</summary>
    /// <returns>False when the tag is never closed.</returns>
    private static bool TryReadTagEnd(string html, int start, out List<(string Name, string Value)> attributes, out int end, out bool selfClosing)
    {
        attributes = new List<(string, string)>();
        selfClosing = false;
        var i = start;
        while (i < html.Length)
        {
            var c = html[i];
            if (c == '>')
            {
                end = i + 1;
                return true;
            }

            if (c == '/')
            {
                selfClosing = true;
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var nameStart = i;
            while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] is not ('=' or '>' or '/'))
            {
                i++;
            }

            var name = html[nameStart..i].ToLowerInvariant();
            while (i < html.Length && char.IsWhiteSpace(html[i]))
            {
                i++;
            }

            var value = string.Empty;
            if (i < html.Length && html[i] == '=')
            {
                i++;
                while (i < html.Length && char.IsWhiteSpace(html[i]))
                {
                    i++;
                }

                if (i < html.Length && html[i] is '"' or '\'')
                {
                    var quote = html[i];
                    var close = html.IndexOf(quote, i + 1);
                    if (close < 0)
                    {
                        end = html.Length;
                        return false;
                    }

                    value = html[(i + 1)..close];
                    i = close + 1;
                }
                else
                {
                    var valueStart = i;
                    while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] != '>')
                    {
                        i++;
                    }

                    value = html[valueStart..i];
                }
            }

            if (name.Length > 0)
            {
                attributes.Add((name, value));
            }
        }

        end = html.Length;
        return false;
    }

    /// <summary>Returns a safe href value from a tag's attributes, or null.</summary>
    private static string? SafeHref(List<(string Name, string Value)> attributes)
    {
        foreach (var (name, value) in attributes)
        {
            if (name != "href")
            {
                continue;
            }

            var decoded = WebUtility.HtmlDecode(value);
            var compact = new StringBuilder(decoded.Length);
            foreach (var c in decoded)
            {
                if (!char.IsControl(c) && !char.IsWhiteSpace(c))
                {
                    compact.Append(c);
                }
            }

            var url = compact.ToString();
            if (url.Length is > 0 and <= 2000
                && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                && !url.Contains('"') && !url.Contains('<') && !url.Contains('>'))
            {
                return url;
            }
        }

        return null;
    }

    /// <summary>Skips to just after the matching end tag of a drop-with-content element (or to the end of the input).</summary>
    private static int SkipToEndTag(string html, int from, string name)
    {
        var search = from;
        while (search < html.Length)
        {
            var lt = html.IndexOf("</", search, StringComparison.Ordinal);
            if (lt < 0)
            {
                return html.Length;
            }

            var nameEnd = lt + 2 + name.Length;
            if (nameEnd <= html.Length && string.Compare(html, lt + 2, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (nameEnd == html.Length || html[nameEnd] is '>' or ' ' or '/' or '\t' or '\n' or '\r'))
            {
                var gt = html.IndexOf('>', nameEnd);
                return gt < 0 ? html.Length : gt + 1;
            }

            search = lt + 2;
        }

        return html.Length;
    }

    /// <summary>Closes the nearest open tag with this name (and the tags opened after it); an unmatched end tag writes nothing.</summary>
    private static void CloseTag(StringBuilder output, Stack<string> open, string name)
    {
        if (!open.Contains(name))
        {
            return;
        }

        while (open.Count > 0)
        {
            var top = open.Pop();
            output.Append("</").Append(top).Append('>');
            if (top == name)
            {
                break;
            }
        }
    }
}
