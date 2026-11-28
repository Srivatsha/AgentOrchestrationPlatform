// File: CellTypeConverter.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: converts one raw cell to a typed value, naturally (brief D3: CSV text stays text, xlsx keeps its cell type, date-styled serials become dates)
// or to a declared type (text, number, integer, boolean, date, datetime), failing with CELL_TYPE_MISMATCH / CELL_DATE_INVALID problems.
// Rules: pure; hand-written number and date parsing, no regular expressions; numbers are finite doubles (NaN, INF and 1e400 are mismatches, SE-T13);
// no thousands separators; no exponent from text; formulas are never evaluated (a cell holds only its saved value).
using System.Globalization;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>A problem found while converting one cell.</summary>
/// <param name="Code">CELL_TYPE_MISMATCH, CELL_DATE_INVALID, CELL_TOO_LONG, CELL_ERROR_VALUE or CELL_FORMULA_NO_VALUE.</param>
/// <param name="Excerpt">A short excerpt of the cell (already sanitised, at most 40 characters), or null.</param>
/// <param name="Expected">For mismatches, the declared type the value did not fit.</param>
internal readonly record struct CellProblem(string Code, string? Excerpt, TableColumnType Expected = TableColumnType.Text);

/// <summary>Cell conversion rules.</summary>
internal static class CellTypeConverter
{
    private const double MaxSafeInteger = 9007199254740992d; // 2^53

    private static readonly string[] IsoFormats = { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss" };

    /// <summary>
    /// Converts a cell to its natural typed value.
    /// Steps: 1) Empty is null; 2) Text, Number and Boolean map directly; 3) a date serial becomes a date or datetime by its fraction, invalid serials
    /// are CELL_DATE_INVALID; 4) ISO date cells map to Date or DateTime; 5) a problem cell passes its problem on.
    /// </summary>
    /// <param name="cell">The raw cell.</param>
    /// <param name="system">The date system.</param>
    /// <param name="value">The value.</param>
    /// <param name="problem">The problem, when false is returned.</param>
    /// <returns>True when the value is usable.</returns>
    public static bool TryNatural(in RawCell cell, DateSystem system, out TableValue value, out CellProblem problem)
    {
        value = TableValue.Null; problem = default;
        switch (cell.Kind)
        {
            case RawKind.Empty: return true;
            case RawKind.Text: value = TableValue.OfText(cell.Text ?? string.Empty); return true;
            case RawKind.Number: value = new TableValue(TableValueKind.Number, null, cell.Number); return true;
            case RawKind.Boolean: value = new TableValue(TableValueKind.Boolean, null, cell.Number); return true;
            case RawKind.IsoDate: value = new TableValue(TableValueKind.Date, cell.Text, 0); return true;
            case RawKind.IsoDateTime: value = new TableValue(TableValueKind.DateTime, cell.Text, 0); return true;
            case RawKind.DateSerial:
                if (!ExcelDateConverter.TryFormat(cell.Number, system, out bool dateOnly, out string iso))
                {
                    problem = new CellProblem(TableReadCodes.CellDateInvalid, null);
                    return false;
                }
                value = new TableValue(dateOnly ? TableValueKind.Date : TableValueKind.DateTime, iso, 0);
                return true;
            default:
                problem = new CellProblem(cell.ProblemCode ?? TableReadCodes.CellTypeMismatch, cell.Text);
                return false;
        }
    }

    /// <summary>
    /// Converts a cell to a declared type.
    /// Steps: 1) Empty is null for every type; 2) a problem cell passes its problem on; 3) dispatch on the declared type; 4) every refusal is a
    /// CELL_TYPE_MISMATCH with a sanitised 40-character excerpt (or CELL_DATE_INVALID for a bad date serial).
    /// </summary>
    /// <param name="cell">The raw cell.</param>
    /// <param name="declared">The declared type (never Mixed).</param>
    /// <param name="options">The options (decimal separator, date format).</param>
    /// <param name="system">The date system.</param>
    /// <param name="value">The converted value.</param>
    /// <param name="problem">The problem, when false is returned.</param>
    /// <returns>True when the value fits the type.</returns>
    public static bool TryDeclared(in RawCell cell, TableColumnType declared, TableReadOptions options, DateSystem system, out TableValue value, out CellProblem problem)
    {
        value = TableValue.Null; problem = default;
        if (cell.Kind == RawKind.Empty) return true;
        if (cell.Kind == RawKind.Problem)
        {
            problem = new CellProblem(cell.ProblemCode ?? TableReadCodes.CellTypeMismatch, cell.Text);
            return false;
        }
        switch (declared)
        {
            case TableColumnType.Text: return ToText(cell, system, out value, out problem);
            case TableColumnType.Number: return ToNumber(cell, options, false, out value, out problem);
            case TableColumnType.Integer: return ToNumber(cell, options, true, out value, out problem);
            case TableColumnType.Boolean: return ToBoolean(cell, out value, out problem);
            case TableColumnType.Date: return ToDate(cell, options, system, false, out value, out problem);
            case TableColumnType.Datetime: return ToDate(cell, options, system, true, out value, out problem);
            default: return TryNatural(cell, system, out value, out problem);
        }
    }

    /// <summary>Converts to text: numbers by invariant round-trip formatting, dates as ISO text, booleans as true/false.</summary>
    private static bool ToText(in RawCell cell, DateSystem system, out TableValue value, out CellProblem problem)
    {
        problem = default;
        switch (cell.Kind)
        {
            case RawKind.Text: case RawKind.IsoDate: case RawKind.IsoDateTime:
                value = TableValue.OfText(cell.Text ?? string.Empty); return true;
            case RawKind.Number:
                value = TableValue.OfText(cell.Number.ToString("R", CultureInfo.InvariantCulture)); return true;
            case RawKind.Boolean:
                value = TableValue.OfText(cell.Number != 0 ? "true" : "false"); return true;
            case RawKind.DateSerial:
                if (!ExcelDateConverter.TryFormat(cell.Number, system, out _, out string iso))
                {
                    value = TableValue.Null;
                    problem = new CellProblem(TableReadCodes.CellDateInvalid, null);
                    return false;
                }
                value = TableValue.OfText(iso); return true;
            default:
                value = TableValue.Null; return true;
        }
    }

    /// <summary>Converts to number or integer.</summary>
    private static bool ToNumber(in RawCell cell, TableReadOptions o, bool integer, out TableValue value, out CellProblem problem)
    {
        value = TableValue.Null; problem = default;
        var want = integer ? TableColumnType.Integer : TableColumnType.Number;
        double d;
        if (cell.Kind == RawKind.Number || cell.Kind == RawKind.DateSerial) d = cell.Number;
        else if (cell.Kind == RawKind.Text)
        {
            if (!TryParseNumber(cell.Text ?? string.Empty, o.DecimalSeparator == TableDecimalSeparator.Comma, out d))
            {
                problem = Mismatch(cell, want); return false;
            }
        }
        else { problem = Mismatch(cell, want); return false; }
        if (double.IsNaN(d) || double.IsInfinity(d)) { problem = Mismatch(cell, want); return false; }
        if (integer)
        {
            if (d != Math.Floor(d) || Math.Abs(d) > MaxSafeInteger) { problem = Mismatch(cell, want); return false; }
            // A text integer is checked exactly: parsing to a double would round 9007199254740993 down to 2^53 and hide the overflow.
            if (cell.Kind == RawKind.Text)
            {
                string norm = (cell.Text ?? string.Empty).Trim().Replace(',', '.');
                if (!decimal.TryParse(norm, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal exact)
                    || Math.Abs(exact) > 9007199254740992m) { problem = Mismatch(cell, want); return false; }
            }
            value = new TableValue(TableValueKind.Integer, null, d);
        }
        else value = new TableValue(TableValueKind.Number, null, d);
        return true;
    }

    /// <summary>Converts to boolean: true/false/yes/no/1/0 (case-insensitive), xlsx booleans, and the numbers 1 and 0.</summary>
    private static bool ToBoolean(in RawCell cell, out TableValue value, out CellProblem problem)
    {
        value = TableValue.Null; problem = default;
        bool? b = null;
        if (cell.Kind == RawKind.Boolean) b = cell.Number != 0;
        else if (cell.Kind == RawKind.Number) b = cell.Number == 1 ? true : cell.Number == 0 ? false : null;
        else if (cell.Kind == RawKind.Text)
        {
            string t = (cell.Text ?? string.Empty).Trim();
            if (t.Equals("true", StringComparison.OrdinalIgnoreCase) || t.Equals("yes", StringComparison.OrdinalIgnoreCase) || t == "1") b = true;
            else if (t.Equals("false", StringComparison.OrdinalIgnoreCase) || t.Equals("no", StringComparison.OrdinalIgnoreCase) || t == "0") b = false;
        }
        if (b is null) { problem = Mismatch(cell, TableColumnType.Boolean); return false; }
        value = new TableValue(TableValueKind.Boolean, null, b.Value ? 1 : 0);
        return true;
    }

    /// <summary>Converts to date or datetime from a serial, an ISO cell, or text (DateFormat or ISO).</summary>
    private static bool ToDate(in RawCell cell, TableReadOptions o, DateSystem system, bool wantTime, out TableValue value, out CellProblem problem)
    {
        value = TableValue.Null; problem = default;
        var want = wantTime ? TableColumnType.Datetime : TableColumnType.Date;
        DateTime dt;
        switch (cell.Kind)
        {
            case RawKind.DateSerial:
            case RawKind.Number:
                if (!ExcelDateConverter.TryConvert(cell.Number, system, out dt))
                {
                    problem = new CellProblem(TableReadCodes.CellDateInvalid, null); return false;
                }
                break;
            case RawKind.IsoDate:
            case RawKind.IsoDateTime:
                if (!TryParseDate(cell.Text ?? string.Empty, null, out dt)) { problem = Mismatch(cell, want); return false; }
                break;
            case RawKind.Text:
                if (!TryParseDate(cell.Text ?? string.Empty, o.DateFormat, out dt)) { problem = Mismatch(cell, want); return false; }
                break;
            default:
                problem = Mismatch(cell, want); return false;
        }
        if (wantTime)
        {
            value = new TableValue(TableValueKind.DateTime, dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), 0);
            return true;
        }
        if (dt.TimeOfDay != TimeSpan.Zero) { problem = Mismatch(cell, want); return false; }
        value = new TableValue(TableValueKind.Date, dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 0);
        return true;
    }

    /// <summary>
    /// Parses a decimal number: optional leading minus, digits, then the chosen separator and digits. No exponent, no plus sign, no thousands separators.
    /// Steps: 1) check the characters; 2) normalise the separator to a dot; 3) parse invariant; 4) reject non-finite results.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="commaSeparator">True when the decimal separator is a comma.</param>
    /// <param name="result">The number.</param>
    /// <returns>True when the text is a finite number.</returns>
    public static bool TryParseNumber(string text, bool commaSeparator, out double result)
    {
        result = 0;
        string t = text.Trim();
        if (t.Length == 0 || t.Length > 400) return false;
        char sep = commaSeparator ? ',' : '.';
        int i = 0;
        if (t[0] == '-') i = 1;
        int digitsBefore = 0, digitsAfter = 0;
        bool seenSep = false;
        for (; i < t.Length; i++)
        {
            char c = t[i];
            if (c >= '0' && c <= '9') { if (seenSep) digitsAfter++; else digitsBefore++; }
            else if (c == sep && !seenSep) seenSep = true;
            else return false;
        }
        if (digitsBefore == 0 || (seenSep && digitsAfter == 0)) return false;
        string norm = commaSeparator ? t.Replace(',', '.') : t;
        if (!double.TryParse(norm, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result)) return false;
        return !double.IsNaN(result) && !double.IsInfinity(result);
    }

    /// <summary>
    /// Parses a date text with the exact format, or the ISO forms when no format is set.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="format">The exact .NET format, or null for ISO.</param>
    /// <param name="value">The date.</param>
    /// <returns>True when parsed.</returns>
    public static bool TryParseDate(string text, string? format, out DateTime value)
    {
        if (text.Length > 64) { value = default; return false; }
        if (string.IsNullOrEmpty(format))
            return DateTime.TryParseExact(text, IsoFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        return DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    /// <summary>Builds the mismatch problem with a sanitised 40-character excerpt of the cell.</summary>
    private static CellProblem Mismatch(in RawCell cell, TableColumnType expected) => new(TableReadCodes.CellTypeMismatch, Excerpt(cell), expected);

    /// <summary>The 40-character excerpt of a cell's value, sanitised.</summary>
    private static string Excerpt(in RawCell cell)
    {
        string raw = cell.Kind switch
        {
            RawKind.Text or RawKind.IsoDate or RawKind.IsoDateTime => cell.Text ?? string.Empty,
            RawKind.Number or RawKind.DateSerial => double.IsFinite(cell.Number) ? cell.Number.ToString("R", CultureInfo.InvariantCulture) : "number",
            RawKind.Boolean => cell.Number != 0 ? "true" : "false",
            _ => string.Empty
        };
        return TableTextSanitizer.Clean(raw, 40);
    }
}
