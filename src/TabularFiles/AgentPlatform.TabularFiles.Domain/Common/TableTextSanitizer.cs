// File: TableTextSanitizer.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: removes characters that must never reach an error text, a sheet name fact or a log (TF-C17, SE-T17): C0 and C1 controls, line and paragraph
// separators, bidirectional overrides and isolates, zero-width characters. Also repairs lone surrogates (SE-T13).
// Rules: pure, linear, no regular expressions (TF-C10).
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Sanitiser for file-derived text placed in messages and facts.</summary>
public static class TableTextSanitizer
{
    /// <summary>U+FFFD, the replacement character.</summary>
    private const char Replacement = (char)0xFFFD;

    /// <summary>
    /// Removes unsafe characters and then cuts the text.
    /// Steps: 1) walk the characters; 2) drop controls, bidi, zero-width and separator characters; 3) stop once <paramref name="max"/> characters are kept
    /// without splitting a surrogate pair; 4) replace a lone surrogate with U+FFFD.
    /// </summary>
    /// <param name="text">The file-derived text (may be null).</param>
    /// <param name="max">The maximum characters kept.</param>
    /// <returns>The clean text (empty for null).</returns>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrEmpty(text) || max <= 0) return string.Empty;
        var sb = new StringBuilder(Math.Min(text.Length, max));
        for (int i = 0; i < text.Length && sb.Length < max; i++)
        {
            char c = text[i];
            if (IsUnsafe(c)) continue;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    if (sb.Length + 2 > max) break;
                    sb.Append(c).Append(text[i + 1]);
                    i++;
                }
                else sb.Append('�');
            }
            else if (char.IsLowSurrogate(c)) sb.Append('�');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Replaces lone surrogates with U+FFFD and otherwise returns the same instance.
    /// Steps: 1) scan once; 2) when none is found return the input; 3) otherwise rebuild the string.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>Text that is valid UTF-16.</returns>
    public static string ReplaceLoneSurrogates(string text)
    {
        int bad = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
                bad = i; break;
            }
            if (char.IsLowSurrogate(c)) { bad = i; break; }
        }
        if (bad < 0) return text;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { sb.Append(c).Append(text[i + 1]); i++; }
            else if (char.IsSurrogate(c)) sb.Append('�');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>True for characters that are removed from messages.</summary>
    /// <param name="c">The character.</param>
    /// <returns>True when unsafe.</returns>
    private static bool IsUnsafe(char c) =>
        c < 0x20 || (c >= 0x7F && c <= 0x9F)
        || c == (char)0x2028 || c == (char)0x2029
        || (c >= (char)0x202A && c <= (char)0x202E) || (c >= (char)0x2066 && c <= (char)0x2069)
        || c == (char)0x200E || c == (char)0x200F || c == (char)0x061C
        || (c >= (char)0x200B && c <= (char)0x200D) || c == (char)0x2060 || c == (char)0xFEFF || c == (char)0x00AD;
}
