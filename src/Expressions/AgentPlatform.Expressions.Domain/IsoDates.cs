// File: IsoDates.cs
// Strict ISO 8601 date parsing and formatting for the expression engine. Hand-written (no DateTime.Parse, no culture) so every language port accepts and
// rejects exactly the same text. Accepted forms: yyyy-MM-dd (midnight UTC) and yyyy-MM-ddTHH:mm:ss[.f to .fff](Z or +HH:mm or -HH:mm). The upper-case T and Z are
// required, ASCII digits only. Everything is normalized to UTC with millisecond precision. A date-time without a Z or offset is refused (it would not be UTC).

using System.Globalization;

namespace AgentPlatform.Expressions.Domain;

/// <summary>Parses and formats ISO 8601 UTC dates.</summary>
public static class IsoDates
{
    /// <summary>Parses an ISO 8601 date or date-time (see the file header for the accepted forms).</summary>
    /// <param name="text">The text.</param>
    /// <param name="utc">The instant in UTC (millisecond precision) on success.</param>
    /// <returns>True when the text is in an accepted form and is a real date and time.</returns>
    /// <remarks>
    /// Steps: check the fixed date layout with ASCII digits; stop with midnight when the text is the date alone; otherwise read T, hh:mm:ss, an optional
    /// fraction of 1 to 3 digits and a Z or hh:mm offset; build the DateTime (the constructor rejects impossible dates) and subtract the offset, refusing
    /// years outside 1 to 9999.
    /// </remarks>
    public static bool TryParse(string text, out DateTime utc)
    {
        utc = default;
        if (text.Length < 10 || !Digits(text, 0, 4) || text[4] != '-' || !Digits(text, 5, 2) || text[7] != '-' || !Digits(text, 8, 2))
        {
            return false;
        }

        var year = Num(text, 0, 4);
        var month = Num(text, 5, 2);
        var day = Num(text, 8, 2);
        try
        {
            if (text.Length == 10)
            {
                utc = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
                return true;
            }

            if (text.Length < 20 || text[10] != 'T' || !Digits(text, 11, 2) || text[13] != ':' || !Digits(text, 14, 2) || text[16] != ':' || !Digits(text, 17, 2))
            {
                return false;
            }

            var hour = Num(text, 11, 2);
            var minute = Num(text, 14, 2);
            var second = Num(text, 17, 2);
            var index = 19;
            var millis = 0;
            if (text[index] == '.')
            {
                index++;
                var start = index;
                while (index < text.Length && char.IsAsciiDigit(text[index]))
                {
                    index++;
                }

                var length = index - start;
                if (length < 1 || length > 3)
                {
                    return false;
                }

                millis = Num(text, start, length) * (length == 1 ? 100 : length == 2 ? 10 : 1);
            }

            var offsetMinutes = 0;
            if (index >= text.Length)
            {
                return false;
            }

            if (text[index] == 'Z' && index == text.Length - 1)
            {
                // UTC.
            }
            else if ((text[index] == '+' || text[index] == '-') && text.Length - index == 6 && Digits(text, index + 1, 2) && text[index + 3] == ':' && Digits(text, index + 4, 2))
            {
                var offsetHours = Num(text, index + 1, 2);
                var offsetPart = Num(text, index + 4, 2);
                if (offsetHours > 23 || offsetPart > 59)
                {
                    return false;
                }

                offsetMinutes = ((offsetHours * 60) + offsetPart) * (text[index] == '-' ? -1 : 1);
            }
            else
            {
                return false;
            }

            var local = new DateTime(year, month, day, hour, minute, second, millis, DateTimeKind.Utc);
            utc = local.AddMinutes(-offsetMinutes);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>Formats an instant as ISO 8601 UTC: yyyy-MM-ddTHH:mm:ss, then .fff only when the milliseconds are not zero (trailing zeros trimmed), then Z.</summary>
    /// <param name="utc">The instant.</param>
    /// <returns>The text.</returns>
    /// <remarks>Steps: format the fixed part; append the millisecond fraction trimmed of trailing zeros when it is not zero; append Z.</remarks>
    public static string Format(DateTime utc)
    {
        var text = utc.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        if (utc.Millisecond != 0)
        {
            text += "." + utc.Millisecond.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0');
        }

        return text + "Z";
    }

    /// <summary>The whole days from <paramref name="a"/> to <paramref name="b"/>, truncated toward zero.</summary>
    /// <param name="a">The first instant.</param>
    /// <param name="b">The second instant.</param>
    /// <returns>(b minus a) in days, truncated toward zero (negative when b is before a).</returns>
    public static long DaysBetween(DateTime a, DateTime b) => (b.Ticks - a.Ticks) / TimeSpan.TicksPerMillisecond / 86_400_000L;

    /// <summary>True when the <paramref name="count"/> characters from <paramref name="start"/> exist and are all ASCII digits.</summary>
    /// <param name="text">The text.</param>
    /// <param name="start">The first position.</param>
    /// <param name="count">How many characters.</param>
    /// <returns>True when all are ASCII digits.</returns>
    private static bool Digits(string text, int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            if (i >= text.Length || !char.IsAsciiDigit(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads <paramref name="count"/> ASCII digits from <paramref name="start"/> as a number (the caller has checked them with Digits).</summary>
    /// <param name="text">The text.</param>
    /// <param name="start">The first position.</param>
    /// <param name="count">How many digits.</param>
    /// <returns>The number.</returns>
    private static int Num(string text, int start, int count)
    {
        var value = 0;
        for (var i = start; i < start + count; i++)
        {
            value = (value * 10) + (text[i] - '0');
        }

        return value;
    }
}
