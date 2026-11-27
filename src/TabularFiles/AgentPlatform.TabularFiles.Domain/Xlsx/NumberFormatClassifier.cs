// File: NumberFormatClassifier.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: decides whether a cell style holds a date format (brief D3, TF-C10, SE-T08). Built-in ids 14 to 22 and 45 to 47 are dates; a custom format
// code is a date when it contains d, m, y, h or s outside quotes, brackets and escapes and is not a pure elapsed-time format such as [h]:mm:ss.
// Rules: a hand-written linear scanner, bounded by the 255-character code limit; NO regular expressions (backtracking is a CPU attack surface).

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Number format classification.</summary>
internal static class NumberFormatClassifier
{
    /// <summary>True for the built-in date and time format ids (14-22, 45-47).</summary>
    /// <param name="id">The numFmtId.</param>
    /// <returns>True when built-in and date-like.</returns>
    public static bool IsBuiltInDate(int id) => (id >= 14 && id <= 22) || (id >= 45 && id <= 47);

    /// <summary>
    /// Classifies a custom format code.
    /// Steps: 1) walk the characters once; 2) skip quoted text, backslash-escaped characters, `_x` padding and `*x` fill pairs; 3) inside brackets only
    /// elapsed-time forms ([h], [hh], [m], [mm], [s], [ss]) are noted, everything else ([Red], [$-409], [&gt;100]) is ignored; 4) outside, note d/y letters
    /// and m/h/s letters (case-insensitive); 5) a code is a date when it has d or y, or has m/h/s and no elapsed-time bracket.
    /// </summary>
    /// <param name="code">The format code (at most 255 characters).</param>
    /// <returns>True when the code formats dates or times.</returns>
    public static bool IsDateFormatCode(string code)
    {
        bool dy = false, mhs = false, elapsed = false;
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            switch (c)
            {
                case '"':
                    i++;
                    while (i < code.Length && code[i] != '"') i++;
                    break;
                case '\\':
                case '_':
                case '*':
                    i++;
                    break;
                case '[':
                {
                    int start = i + 1;
                    while (i < code.Length && code[i] != ']') i++;
                    string inner = code.Substring(start, Math.Max(0, Math.Min(i, code.Length) - start));
                    if (IsElapsedToken(inner)) elapsed = true;
                    break;
                }
                default:
                    char l = char.ToLowerInvariant(c);
                    if (l == 'd' || l == 'y') dy = true;
                    else if (l == 'm' || l == 'h' || l == 's') mhs = true;
                    break;
            }
        }
        return dy || (mhs && !elapsed);
    }

    /// <summary>True for an elapsed-time bracket body: h, hh, m, mm, s or ss (case-insensitive).</summary>
    private static bool IsElapsedToken(string inner)
    {
        if (inner.Length == 0 || inner.Length > 2) return false;
        char first = char.ToLowerInvariant(inner[0]);
        if (first != 'h' && first != 'm' && first != 's') return false;
        return inner.Length == 1 || char.ToLowerInvariant(inner[1]) == first;
    }
}
