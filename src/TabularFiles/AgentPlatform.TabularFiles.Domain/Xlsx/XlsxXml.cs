// File: XlsxXml.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: small XmlReader helpers shared by the xlsx parts: bounded element text, the rich-string walker used for shared strings and inline strings
// (concatenates `t` runs, skips `rPh` phonetic runs), OOXML `_xHHHH_` escape decoding with lone surrogates replaced (SE-T13), and a package-name resolver.
// Rules: text is counted and capped, never pre-sized from file-declared counts (SE-T07); the readers passed in are already hardened by SafeXml.
using System.Text;
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Xml helpers for xlsx parts.</summary>
internal static class XlsxXml
{
    /// <summary>
    /// Reads the text of the element the reader is positioned on, keeping at most cap+1 characters, and moves past the element's end.
    /// Steps: 1) an empty element yields ""; 2) walk the children: text, whitespace and CDATA nodes are appended while below the cap; other nodes are
    /// skipped; 3) return the text and the true length counted up to cap+1.
    /// </summary>
    /// <param name="xr">The reader, on the start tag.</param>
    /// <param name="cap">The most characters to keep.</param>
    /// <param name="counted">The characters seen, counted up to cap+1.</param>
    /// <returns>The kept text (at most cap+1 characters).</returns>
    public static string ReadText(XmlReader xr, int cap, out int counted)
    {
        counted = 0;
        if (xr.IsEmptyElement) { xr.Read(); return string.Empty; }
        int depth = xr.Depth;
        var sb = new StringBuilder();
        xr.Read();
        while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == depth))
        {
            if (xr.NodeType == XmlNodeType.Text || xr.NodeType == XmlNodeType.Whitespace || xr.NodeType == XmlNodeType.SignificantWhitespace || xr.NodeType == XmlNodeType.CDATA)
            {
                string v = xr.Value;
                int room = cap + 1 - sb.Length;
                if (room > 0) sb.Append(v, 0, Math.Min(room, v.Length));
                counted = (int)Math.Min((long)cap + 1, (long)counted + v.Length);
                xr.Read();
            }
            else if (xr.NodeType == XmlNodeType.Element) xr.Skip();
            else xr.Read();
        }
        if (!xr.EOF) xr.Read();
        return sb.ToString();
    }

    /// <summary>
    /// Reads a rich string element (`si` or `is`): the concatenation of its `t` runs, without `rPh` phonetic runs.
    /// Steps: 1) walk every node inside; 2) `rPh` is skipped whole; 3) `t` text is appended (bounded); 4) other elements are entered; 5) the end tag of
    /// the element is consumed. The text is returned decoded (`_xHHHH_`); a string over 32,767 characters is reported as too long and its text is dropped.
    /// </summary>
    /// <param name="xr">The reader, on the start tag.</param>
    /// <param name="tooLong">True when the string exceeds 32,767 characters.</param>
    /// <param name="counted">Characters counted (up to 32,768).</param>
    /// <returns>The decoded text, or empty when too long.</returns>
    public static string ReadRichString(XmlReader xr, out bool tooLong, out int counted)
    {
        tooLong = false; counted = 0;
        if (xr.IsEmptyElement) { xr.Read(); return string.Empty; }
        int depth = xr.Depth;
        var sb = new StringBuilder();
        long total = 0;
        xr.Read();
        while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == depth))
        {
            if (xr.NodeType == XmlNodeType.Element)
            {
                if (xr.LocalName == "rPh") { xr.Skip(); continue; }
                if (xr.LocalName == "t")
                {
                    string part = ReadText(xr, TableReadLimits.MaxCellChars, out int c);
                    total += c;
                    if (total <= TableReadLimits.MaxCellChars) sb.Append(part);
                    continue;
                }
            }
            xr.Read();
        }
        if (!xr.EOF) xr.Read();
        counted = (int)Math.Min(total, TableReadLimits.MaxCellChars + 1);
        if (total > TableReadLimits.MaxCellChars) { tooLong = true; return string.Empty; }
        return DecodeEscapes(sb.ToString());
    }

    /// <summary>
    /// Decodes OOXML `_xHHHH_` escapes (four hex digits between `_x` and `_`) and replaces lone surrogates with U+FFFD.
    /// Steps: 1) scan once; 2) at `_x` check for four hex digits and a closing underscore; 3) append the decoded char and skip the sequence;
    /// 4) repair lone surrogates (two escapes forming a pair stay a pair).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The decoded text.</returns>
    public static string DecodeEscapes(string text)
    {
        if (text.IndexOf("_x", StringComparison.Ordinal) < 0) return TableTextSanitizer.ReplaceLoneSurrogates(text);
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '_' && i + 6 < text.Length && text[i + 1] == 'x' && text[i + 6] == '_'
                && IsHex(text[i + 2]) && IsHex(text[i + 3]) && IsHex(text[i + 4]) && IsHex(text[i + 5]))
            {
                sb.Append((char)Convert.ToInt32(text.Substring(i + 2, 4), 16));
                i += 6;
            }
            else sb.Append(text[i]);
        }
        return TableTextSanitizer.ReplaceLoneSurrogates(sb.ToString());
    }

    /// <summary>True for a hexadecimal digit.</summary>
    private static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    /// <summary>
    /// Resolves a relationship target to a package part name (TF-C06, SE-T05).
    /// Steps: 1) refuse a scheme, `?`, `#`, backslash or control character; 2) percent-decode once and re-check; 3) a leading slash resolves from the
    /// package root, otherwise from the source part's folder; 4) normalise `.` and `..` segments; leaving the package is FILE_UNSAFE.
    /// </summary>
    /// <param name="sourcePart">The part holding the relationship (for example xl/workbook.xml), or empty for the package root.</param>
    /// <param name="target">The Target attribute.</param>
    /// <returns>The normalised part name without a leading slash.</returns>
    public static string ResolveTarget(string sourcePart, string target)
    {
        if (string.IsNullOrEmpty(target) || target.Length > 512) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        CheckTarget(target);
        string decoded;
        try { decoded = Uri.UnescapeDataString(target); }
        catch (UriFormatException) { throw TableReadCodes.Fail(TableReadCodes.FileUnsafe); }
        CheckTarget(decoded);
        string combined;
        if (decoded.StartsWith('/')) combined = decoded.Substring(1);
        else
        {
            int slash = sourcePart.LastIndexOf('/');
            string folder = slash >= 0 ? sourcePart.Substring(0, slash + 1) : string.Empty;
            combined = folder + decoded;
        }
        var parts = new List<string>();
        foreach (string seg in combined.Split('/'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..")
            {
                if (parts.Count == 0) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(seg);
        }
        if (parts.Count == 0) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        return string.Join('/', parts);
    }

    /// <summary>Refuses characters that make a relationship target unsafe: `:`, `?`, `#`, backslash and controls.</summary>
    private static void CheckTarget(string t)
    {
        foreach (char c in t)
            if (c == ':' || c == '?' || c == '#' || c == '\\' || c < 0x20 || c == 0x7F) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
    }
}
