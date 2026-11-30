// File: TextFormats.cs
// The fixed allow-list of ToString formats and the pure text helpers (ToUpper, ToLower, Trim). No culture, no .NET format strings are ever passed through: the
// numeric format is parsed by hand into a small description and applied to the exact decimal, so every language port produces identical text.
// Numeric formats use only the characters 0 # . , (1 to 32 characters, at most one point); the one date format is yyyy-MM-dd. Anything else is InvalidFormat.

using System.Globalization;

namespace AgentPlatform.Expressions.Domain;

/// <summary>A parsed numeric format.</summary>
/// <param name="Grouping">True when the integer part holds a comma (digits are grouped in threes with ',').</param>
/// <param name="MinInt">The least integer digits (the number of 0 in the integer part).</param>
/// <param name="MinFrac">The least fraction digits (the number of 0 in the fraction part).</param>
/// <param name="MaxFrac">The most fraction digits (the length of the fraction part, at most 10).</param>
internal sealed record NumericFormat(bool Grouping, int MinInt, int MinFrac, int MaxFrac);

/// <summary>The allow-listed formats and text helpers.</summary>
internal static class TextFormats
{
    /// <summary>The one allowed date format.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>Longest numeric format, in characters.</summary>
    public const int MaxFormatLength = 32;

    /// <summary>Classifies a format string.</summary>
    /// <param name="format">The format.</param>
    /// <param name="isDate">True when it is the date format.</param>
    /// <param name="numeric">The numeric description when it is a numeric format.</param>
    /// <returns>True when the format is on the allow-list.</returns>
    /// <remarks>
    /// Steps: the exact text yyyy-MM-dd is the date format. Otherwise the length must be 1 to 32, every character one of 0 # . , and at most one point. Split at the
    /// point. The integer part (digits and commas) must have its digit characters (commas removed) in the form #* 0*, and a comma may not be first, last or next to
    /// another comma. The fraction part (if a point is present it must be non-empty, at most 10 characters) is 0* #* with no comma. At least one digit character
    /// must exist overall.
    /// </remarks>
    public static bool TryParse(string format, out bool isDate, out NumericFormat? numeric)
    {
        isDate = false;
        numeric = null;
        if (format == DateFormat)
        {
            isDate = true;
            return true;
        }

        if (format.Length == 0 || format.Length > MaxFormatLength || format.Any(c => c is not ('0' or '#' or '.' or ',')))
        {
            return false;
        }

        var point = format.IndexOf('.');
        if (point >= 0 && format.IndexOf('.', point + 1) >= 0)
        {
            return false;
        }

        var integerPart = point < 0 ? format : format[..point];
        var fractionPart = point < 0 ? string.Empty : format[(point + 1)..];
        if (point >= 0 && (fractionPart.Length == 0 || fractionPart.Length > 10 || fractionPart.Contains(',')))
        {
            return false;
        }

        if (integerPart.Length > 0 && (integerPart[0] == ',' || integerPart[^1] == ',' || integerPart.Contains(",,")))
        {
            return false;
        }

        var digits = integerPart.Replace(",", string.Empty, StringComparison.Ordinal);
        var firstZero = digits.IndexOf('0');
        if (firstZero >= 0 && digits[firstZero..].Contains('#'))
        {
            return false;
        }

        var zeroEnd = fractionPart.TrimEnd('#');
        if (zeroEnd.Contains('#') || fractionPart.TrimStart('0').Any(c => c == '0'))
        {
            return false;
        }

        if (digits.Length + fractionPart.Length == 0)
        {
            return false;
        }

        numeric = new NumericFormat(integerPart.Contains(','), digits.Count(c => c == '0'), fractionPart.Count(c => c == '0'), fractionPart.Length);
        return true;
    }

    /// <summary>Formats a number with a numeric format.</summary>
    /// <param name="value">The number.</param>
    /// <param name="format">The parsed format.</param>
    /// <returns>The text.</returns>
    /// <remarks>
    /// Steps: round half away from zero to the most fraction digits; take the canonical text of the magnitude and split it at the point; the integer digits are
    /// empty when the integer is 0 and no integer 0 is required, and are padded on the left with zeros to the least integer digits; with grouping insert ',' every
    /// three digits from the right; pad the fraction on the right with zeros to the least fraction digits (it has no trailing zeros otherwise); add '-' only when
    /// the rounded value is below zero (never "-0"). Invariant culture: the point is '.', the group separator ','.
    /// </remarks>
    public static string FormatNumber(decimal value, NumericFormat format)
    {
        var rounded = DecimalMath.Round(value, format.MaxFrac);
        var canonical = DecimalMath.ToCanonical(Math.Abs(rounded));
        var point = canonical.IndexOf('.');
        var integer = point < 0 ? canonical : canonical[..point];
        var fraction = point < 0 ? string.Empty : canonical[(point + 1)..];
        if (integer == "0")
        {
            integer = string.Empty;
        }

        integer = integer.PadLeft(format.MinInt, '0');
        if (format.Grouping && integer.Length > 3)
        {
            var builder = new System.Text.StringBuilder();
            for (var i = 0; i < integer.Length; i++)
            {
                if (i > 0 && (integer.Length - i) % 3 == 0)
                {
                    builder.Append(',');
                }

                builder.Append(integer[i]);
            }

            integer = builder.ToString();
        }

        fraction = fraction.PadRight(format.MinFrac, '0');
        return (rounded < 0m ? "-" : string.Empty) + integer + (fraction.Length > 0 ? "." + fraction : string.Empty);
    }

    /// <summary>Formats a date with the date format.</summary>
    /// <param name="utc">The instant.</param>
    /// <returns>yyyy-MM-dd of the UTC date.</returns>
    public static string FormatDate(DateTime utc) => utc.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>Upper-cases only ASCII letters a to z (no culture, so every port agrees).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The upper-cased text.</returns>
    public static string ToUpperAscii(string text) => Map(text, 'a', 'z', -32);

    /// <summary>Lower-cases only ASCII letters A to Z.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The lower-cased text.</returns>
    public static string ToLowerAscii(string text) => Map(text, 'A', 'Z', 32);

    /// <summary>Removes leading and trailing space, tab, carriage return and line feed (and nothing else).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The trimmed text.</returns>
    public static string TrimAscii(string text) => text.Trim(' ', '\t', '\r', '\n');

    /// <summary>Shifts every character in a range by a fixed amount and leaves all others alone (the shared body of ToUpperAscii and ToLowerAscii).</summary>
    /// <param name="text">The text.</param>
    /// <param name="from">The first character of the range to shift.</param>
    /// <param name="to">The last character of the range to shift.</param>
    /// <param name="shift">The amount added to each character in the range (-32 turns a to z into A to Z; 32 the reverse).</param>
    /// <returns>The mapped text (always a new string).</returns>
    /// <remarks>Steps: copy the characters; add the shift to those between from and to inclusive; surrogates and all other characters pass through unchanged.</remarks>
    private static string Map(string text, char from, char to, int shift)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= from && chars[i] <= to)
            {
                chars[i] = (char)(chars[i] + shift);
            }
        }

        return new string(chars);
    }
}
