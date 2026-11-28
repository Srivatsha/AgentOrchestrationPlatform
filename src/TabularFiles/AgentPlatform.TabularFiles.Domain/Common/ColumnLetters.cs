// File: ColumnLetters.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: spreadsheet column letters (A, B, ..., Z, AA, ..., XFD) and cell references like D12, in both directions. Pure, linear.
using System.Globalization;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Column letter helpers.</summary>
internal static class ColumnLetters
{
    /// <summary>
    /// Converts a 1-based column number to letters (1 = A, 27 = AA).
    /// Steps: 1) repeatedly take (n-1) mod 26; 2) prepend the letter; 3) continue with (n-1)/26.
    /// </summary>
    /// <param name="column">The 1-based column.</param>
    /// <returns>The letters.</returns>
    public static string ToLetters(int column)
    {
        if (column < 1) return "A";
        var chars = new char[8];
        int pos = chars.Length;
        int n = column;
        while (n > 0 && pos > 0)
        {
            n--;
            chars[--pos] = (char)('A' + n % 26);
            n /= 26;
        }
        return new string(chars, pos, chars.Length - pos);
    }

    /// <summary>The cell reference text for a row and 1-based column, for example D12.</summary>
    /// <param name="column">The 1-based column.</param>
    /// <param name="row">The row.</param>
    /// <returns>The reference.</returns>
    public static string Reference(int column, int row) => ToLetters(column) + row.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses a reference such as "D12" (upper-case letters, then digits without a leading zero).
    /// Steps: 1) read letters, at most 3; 2) read digits, at most 7; 3) range check against column 16,384 and row 1,048,576.
    /// </summary>
    /// <param name="reference">The reference text.</param>
    /// <param name="column">The 1-based column.</param>
    /// <param name="row">The row.</param>
    /// <returns>True when well formed and in range.</returns>
    public static bool TryParse(string? reference, out int column, out int row)
    {
        column = 0; row = 0;
        if (string.IsNullOrEmpty(reference)) return false;
        int i = 0;
        while (i < reference.Length && reference[i] >= 'A' && reference[i] <= 'Z')
        {
            if (i >= 3) return false;
            column = column * 26 + (reference[i] - 'A' + 1);
            i++;
        }
        if (i == 0 || i == reference.Length || reference.Length - i > 7 || reference[i] == '0') return false;
        for (; i < reference.Length; i++)
        {
            char c = reference[i];
            if (c < '0' || c > '9') return false;
            row = row * 10 + (c - '0');
        }
        return column >= 1 && column <= TableReadLimits.MaxExcelColumn && row >= 1 && row <= TableReadLimits.MaxExcelRow;
    }
}
