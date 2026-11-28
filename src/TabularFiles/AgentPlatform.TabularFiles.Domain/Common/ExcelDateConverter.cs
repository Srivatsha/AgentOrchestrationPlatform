// File: ExcelDateConverter.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: Excel date serials to dates (brief D3). 1900 system: serials 1 to 59 = 1899-12-31 + serial, serial 60 (the nonexistent 1900-02-29) is invalid,
// 61 and above = 1899-12-30 + serial. 1904 system: 1904-01-01 + serial. Negative serials and serials above 2958465 (9999-12-31) are invalid.
// Decision recorded here: serials from 0 up to (not including) 1 use the 1..59 rule (1899-12-31 + serial), so a time-only cell shows 1899-12-31Thh:mm:ss.
// Rules: pure; times are rounded to the second; no time zone.
using System.Globalization;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Converts Excel serial numbers to dates.</summary>
internal static class ExcelDateConverter
{
    /// <summary>The highest serial of the 1900 system (9999-12-31).</summary>
    public const double MaxSerial1900 = 2958465;

    /// <summary>
    /// Converts a serial to a DateTime.
    /// Steps: 1) reject non-finite, negative and too large serials; 2) round to whole seconds and split into days and seconds; 3) apply the day mapping of
    /// the date system (1900 rule with the serial-60 hole); 4) add the seconds; 5) reject results beyond 9999-12-31.
    /// </summary>
    /// <param name="serial">The serial.</param>
    /// <param name="system">The date system.</param>
    /// <param name="value">The date and time.</param>
    /// <returns>True when the serial is a valid date.</returns>
    public static bool TryConvert(double serial, DateSystem system, out DateTime value)
    {
        value = default;
        if (double.IsNaN(serial) || double.IsInfinity(serial) || serial < 0 || serial > MaxSerial1900 + 1) return false;
        double totalSeconds = Math.Round(serial * 86400.0, MidpointRounding.AwayFromZero);
        long days = (long)Math.Floor(totalSeconds / 86400.0);
        long secs = (long)(totalSeconds - days * 86400.0);
        DateTime baseDate;
        if (system == DateSystem.D1904)
        {
            baseDate = new DateTime(1904, 1, 1);
        }
        else
        {
            if (serial > MaxSerial1900) return false;
            if (days == 60) return false;
            baseDate = days < 60 ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30);
        }
        try
        {
            value = baseDate.AddDays(days).AddSeconds(secs);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        return value.Year <= 9999;
    }

    /// <summary>
    /// Formats a converted serial the way the output does: a date when the serial has no fraction, else a datetime.
    /// Steps: 1) convert; 2) pick the form by the fraction of the original serial.
    /// </summary>
    /// <param name="serial">The serial.</param>
    /// <param name="system">The date system.</param>
    /// <param name="isDateOnly">True when the result is a date (yyyy-MM-dd).</param>
    /// <param name="iso">The ISO text.</param>
    /// <returns>True when the serial is a valid date.</returns>
    public static bool TryFormat(double serial, DateSystem system, out bool isDateOnly, out string iso)
    {
        iso = string.Empty;
        isDateOnly = serial == Math.Floor(serial);
        if (!TryConvert(serial, system, out var dt)) return false;
        iso = isDateOnly ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        return true;
    }
}
