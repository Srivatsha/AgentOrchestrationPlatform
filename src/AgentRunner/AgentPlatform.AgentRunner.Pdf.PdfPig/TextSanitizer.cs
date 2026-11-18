// File: TextSanitizer.cs
// The one character filter for text that comes OUT of a PDF (build-pdf-document-reading). Document text is untrusted data that is handed to a language model,
// so characters that hide or reorder text for a human reader, or that smuggle instructions in invisible form, are removed before the text goes anywhere:
//   * C0/C1 control characters, except the line feed and the tab the layout analyzer itself writes;
//   * Format characters (Unicode category Cf): zero-width space and joiners (U+200B..U+200D, U+2060), the byte-order mark, bidirectional overrides and
//     isolates (U+202A..U+202E, U+2066..U+2069) and the tag characters (U+E0000..U+E007F, the "invisible text" trick);
//   * line and paragraph separators (U+2028, U+2029);
//   * unassigned code points (category Cn) and lone surrogates (which cannot be written as JSON at all).
// Private-use characters are kept (some invoice fonts map glyphs there); they cannot hide text. The filter runs in the worker on every word (so page text and
// table cells are covered) and again in the Runner on everything the worker returns, because the worker is the process that touched the hostile file.

using System.Globalization;
using System.Text;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Strips invisible, control and invalid characters from text read out of a PDF.</summary>
internal static class TextSanitizer
{
    /// <summary>Returns the text without the characters listed in the file header; valid surrogate pairs (for example emoji or rare scripts) are kept.</summary>
    /// <param name="text">The raw text, or null.</param>
    /// <returns>The cleaned text; the same instance when nothing had to be removed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Scan once; the common case (nothing to remove) returns the input without allocating.
    /// 2. Otherwise copy every kept character, reading a surrogate pair as one code point and dropping a lone surrogate.
    /// </remarks>
    public static string CleanText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (!NeedsCleaning(text))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                var codePoint = char.ConvertToUtf32(c, text[i + 1]);
                if (Keep(codePoint))
                {
                    builder.Append(c).Append(text[i + 1]);
                }

                i++;
                continue;
            }

            if (!char.IsSurrogate(c) && Keep(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static bool NeedsCleaning(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsSurrogate(c))
            {
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    if (!Keep(char.ConvertToUtf32(c, text[i + 1])))
                    {
                        return true;
                    }

                    i++;
                    continue;
                }

                return true;
            }

            if (!Keep(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Keep(int codePoint)
    {
        if (codePoint is '\n' or '\t')
        {
            return true;
        }

        return CharUnicodeInfo.GetUnicodeCategory(codePoint) is not (
            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate);
    }
}
