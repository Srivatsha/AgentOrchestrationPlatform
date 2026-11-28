// File: TableReadOptionsParser.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the parser of the text forms of the `file.read_table` node properties (brief D1) so T2 can build TableReadOptions from a property bag and return
// plain Validation messages. Property names are exactly the node's: Format, Sheet, HeaderRow, Delimiter, Encoding, ColumnTypes, DecimalSeparator,
// DateFormat, Columns, MaxRows, IfMoreRows, OnBadRow, SkipEmptyRows. ArtifactId is not parsed here (the executor owns it).
// Text forms: enums are case-insensitive words (utf-8, windows-1252, takeFirst, ...); ColumnTypes is one `name = type` per line; Columns is one name per line;
// numbers are whole numbers; booleans are true or false. A missing or blank value means the default.
// Rules: pure and linear; messages are plain, fixed wording and quote only a 40-character sanitised excerpt of what the author typed.
using System.Globalization;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The outcome of parsing a property bag.</summary>
/// <param name="Options">The options (best effort, defaults for what failed to parse).</param>
/// <param name="Errors">The plain messages; empty when valid.</param>
public sealed record TableOptionsParseResult(TableReadOptions Options, IReadOnlyList<string> Errors)
{
    /// <summary>True when there are no messages.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Parses the node's text properties into <see cref="TableReadOptions"/>.</summary>
public static class TableReadOptionsParser
{
    /// <summary>
    /// Parses a property bag.
    /// Steps: 1) read each property by its exact name, blank meaning default; 2) parse enums, numbers and booleans, collecting a message for each bad token;
    /// 3) parse ColumnTypes and Columns lines; 4) run TableReadOptions.Validate for range and character rules not already reported.
    /// </summary>
    /// <param name="properties">The node's properties as strings (missing or null means default).</param>
    /// <returns>The options and the messages.</returns>
    public static TableOptionsParseResult Parse(IReadOnlyDictionary<string, string?> properties)
    {
        var errors = new List<string>();
        string? Get(string name) => properties.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        var o = new TableReadOptions();
        string? format = Get("Format");
        if (format is not null)
        {
            if (Eq(format, "auto")) o = o with { Format = TableFormat.Auto };
            else if (Eq(format, "csv")) o = o with { Format = TableFormat.Csv };
            else if (Eq(format, "xlsx")) o = o with { Format = TableFormat.Xlsx };
            else errors.Add("Format must be auto, csv or xlsx.");
        }

        o = o with { Sheet = properties.TryGetValue("Sheet", out var sheet) && !string.IsNullOrWhiteSpace(sheet) ? sheet : null };

        string? header = Get("HeaderRow");
        if (header is not null)
        {
            if (TryWhole(header, out int h)) o = o with { HeaderRow = h };
            else errors.Add("Header row must be a whole number from 0 to 100.");
        }

        string? delim = Get("Delimiter");
        if (delim is not null)
        {
            if (Eq(delim, "auto")) o = o with { Delimiter = TableDelimiter.Auto };
            else if (Eq(delim, "comma")) o = o with { Delimiter = TableDelimiter.Comma };
            else if (Eq(delim, "semicolon")) o = o with { Delimiter = TableDelimiter.Semicolon };
            else if (Eq(delim, "tab")) o = o with { Delimiter = TableDelimiter.Tab };
            else if (Eq(delim, "pipe")) o = o with { Delimiter = TableDelimiter.Pipe };
            else errors.Add("Delimiter must be auto, comma, semicolon, tab or pipe.");
        }

        string? enc = Get("Encoding");
        if (enc is not null)
        {
            if (Eq(enc, "auto")) o = o with { Encoding = TableEncoding.Auto };
            else if (Eq(enc, "utf-8")) o = o with { Encoding = TableEncoding.Utf8 };
            else if (Eq(enc, "utf-16")) o = o with { Encoding = TableEncoding.Utf16 };
            else if (Eq(enc, "windows-1252")) o = o with { Encoding = TableEncoding.Windows1252 };
            else errors.Add("Encoding must be auto, utf-8, utf-16 or windows-1252.");
        }

        string? dec = Get("DecimalSeparator");
        if (dec is not null)
        {
            if (Eq(dec, "dot")) o = o with { DecimalSeparator = TableDecimalSeparator.Dot };
            else if (Eq(dec, "comma")) o = o with { DecimalSeparator = TableDecimalSeparator.Comma };
            else errors.Add("Decimal separator must be dot or comma.");
        }

        o = o with { DateFormat = Get("DateFormat") };

        string? maxRows = Get("MaxRows");
        if (maxRows is not null)
        {
            if (TryWhole(maxRows, out int m)) o = o with { MaxRows = m };
            else errors.Add("Max rows must be a whole number from 1 to 500.");
        }

        string? more = Get("IfMoreRows");
        if (more is not null)
        {
            if (Eq(more, "fail")) o = o with { IfMoreRows = TableIfMoreRows.Fail };
            else if (Eq(more, "takeFirst")) o = o with { IfMoreRows = TableIfMoreRows.TakeFirst };
            else errors.Add("If more rows must be fail or takeFirst.");
        }

        string? bad = Get("OnBadRow");
        if (bad is not null)
        {
            if (Eq(bad, "fail")) o = o with { OnBadRow = TableOnBadRow.Fail };
            else if (Eq(bad, "skip")) o = o with { OnBadRow = TableOnBadRow.Skip };
            else errors.Add("If a row has a problem must be fail or skip.");
        }

        string? skipEmpty = Get("SkipEmptyRows");
        if (skipEmpty is not null)
        {
            if (Eq(skipEmpty, "true")) o = o with { SkipEmptyRows = true };
            else if (Eq(skipEmpty, "false")) o = o with { SkipEmptyRows = false };
            else errors.Add("Skip empty rows must be true or false.");
        }

        properties.TryGetValue("ColumnTypes", out var columnTypesText);
        o = o with { ColumnTypes = ParseColumnTypes(columnTypesText, errors) };
        properties.TryGetValue("Columns", out var columnsText);
        o = o with { Columns = ParseColumns(columnsText) };

        foreach (var message in o.Validate())
            if (!errors.Contains(message) && !SameSubject(errors, message)) errors.Add(message);
        return new TableOptionsParseResult(o, errors);
    }

    /// <summary>
    /// Parses ColumnTypes text: one `name = type` per line (blank lines ignored, at most 200 lines).
    /// Steps: 1) split on newlines; 2) each line splits at the first `=`; 3) the type word must be text, number, integer, boolean, date or datetime;
    /// 4) a repeated name is a message.
    /// </summary>
    /// <param name="text">The property text (may be null).</param>
    /// <param name="errors">Receives messages.</param>
    /// <returns>The declarations.</returns>
    public static IReadOnlyList<ColumnTypeDeclaration> ParseColumnTypes(string? text, List<string> errors)
    {
        var result = new List<ColumnTypeDeclaration>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int lines = 0;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (++lines > TableReadLimits.MaxOptionLines) { errors.Add("Column types has more than 200 lines."); break; }
            int eq = line.IndexOf('=');
            if (eq <= 0 || eq == line.Length - 1)
            {
                errors.Add($"Column types line {lines} must look like: Amount = number.");
                continue;
            }
            string name = line.Substring(0, eq).Trim();
            string type = line.Substring(eq + 1).Trim();
            TableColumnType? t = type.ToLowerInvariant() switch
            {
                "text" => TableColumnType.Text, "number" => TableColumnType.Number, "integer" => TableColumnType.Integer,
                "boolean" => TableColumnType.Boolean, "date" => TableColumnType.Date, "datetime" => TableColumnType.Datetime, _ => null
            };
            if (name.Length == 0 || t is null)
            {
                errors.Add($"Column type: choose a type for '{TableTextSanitizer.Clean(name, 40)}' (text, number, integer, boolean, date or datetime).");
                continue;
            }
            if (!seen.Add(name)) { errors.Add($"Column types names '{TableTextSanitizer.Clean(name, 40)}' more than once."); continue; }
            result.Add(new ColumnTypeDeclaration(name, t.Value));
        }
        return result;
    }

    /// <summary>
    /// Parses Columns text: one column name per line (blank lines ignored; the 200-line limit is reported by Validate).
    /// </summary>
    /// <param name="text">The property text (may be null).</param>
    /// <returns>The names in order.</returns>
    public static IReadOnlyList<string> ParseColumns(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0) result.Add(line);
        }
        return result;
    }

    /// <summary>Case-insensitive word equality.</summary>
    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses a whole number (digits only, optional sign), without throwing.</summary>
    private static bool TryWhole(string s, out int value) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    /// <summary>True when an earlier message already covers the same subject (the first words of the Validate message).</summary>
    private static bool SameSubject(List<string> errors, string message)
    {
        string head = message.Length > 10 ? message.Substring(0, 10) : message;
        return errors.Any(e => e.StartsWith(head, StringComparison.Ordinal));
    }
}
