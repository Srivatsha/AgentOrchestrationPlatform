// File: TableReadOptions.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the options of one table read. Every property of the `file.read_table` node (brief D1) except ArtifactId is carried here as a typed value.
// T2 builds the options from the node's property bag with TableReadOptionsParser (text forms, plain Validation messages); programmatic callers
// may construct the record directly and call Validate().
// Rules: pure data; no I/O. Platform maxima live in TableReadLimits and configuration may only lower them.
using System.Globalization;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The declared format of the file (`Format` property). <c>Auto</c> decides from the bytes.</summary>
public enum TableFormat
{
    /// <summary>Zip signature means xlsx, otherwise CSV.</summary>
    Auto,
    /// <summary>The file must be CSV.</summary>
    Csv,
    /// <summary>The file must be an xlsx workbook.</summary>
    Xlsx
}

/// <summary>The CSV delimiter (`Delimiter` property).</summary>
public enum TableDelimiter
{
    /// <summary>Detected from the first 64 KiB.</summary>
    Auto,
    /// <summary>Comma.</summary>
    Comma,
    /// <summary>Semicolon.</summary>
    Semicolon,
    /// <summary>Tab.</summary>
    Tab,
    /// <summary>Pipe.</summary>
    Pipe
}

/// <summary>The CSV text encoding (`Encoding` property).</summary>
public enum TableEncoding
{
    /// <summary>A BOM decides; without one the bytes must be valid UTF-8.</summary>
    Auto,
    /// <summary>Strict UTF-8.</summary>
    Utf8,
    /// <summary>UTF-16; a BOM decides the byte order, otherwise little-endian.</summary>
    Utf16,
    /// <summary>Windows-1252 through the code pages provider of the shared framework (never registered globally).</summary>
    Windows1252
}

/// <summary>How text becomes a number (`DecimalSeparator` property).</summary>
public enum TableDecimalSeparator
{
    /// <summary>1234.56</summary>
    Dot,
    /// <summary>1234,56</summary>
    Comma
}

/// <summary>What happens when there are more data rows than MaxRows (`IfMoreRows` property).</summary>
public enum TableIfMoreRows
{
    /// <summary>Fail with TABLE_TOO_MANY_ROWS.</summary>
    Fail,
    /// <summary>Keep the first MaxRows and mark the result truncated.</summary>
    TakeFirst
}

/// <summary>What happens when a row has a problem (`OnBadRow` property).</summary>
public enum TableOnBadRow
{
    /// <summary>Stop at the first bad row.</summary>
    Fail,
    /// <summary>Leave the row out and list it in `skipped`.</summary>
    Skip
}

/// <summary>The type of a column: a declared type, or the natural type found in the file.</summary>
public enum TableColumnType
{
    /// <summary>Text.</summary>
    Text,
    /// <summary>A finite number.</summary>
    Number,
    /// <summary>A whole number within +/- 2^53.</summary>
    Integer,
    /// <summary>true or false.</summary>
    Boolean,
    /// <summary>A date (yyyy-MM-dd).</summary>
    Date,
    /// <summary>A date and time (yyyy-MM-ddTHH:mm:ss).</summary>
    Datetime,
    /// <summary>Natural types only: the column holds values of more than one type.</summary>
    Mixed
}

/// <summary>One line of `ColumnTypes`: a column (field name or exact header text) and its declared type.</summary>
/// <param name="Name">The field name or the exact header text.</param>
/// <param name="Type">The declared type (never Mixed).</param>
public sealed record ColumnTypeDeclaration(string Name, TableColumnType Type);

/// <summary>The options of one read (brief D1). Defaults equal the node's defaults.</summary>
public sealed record TableReadOptions
{
    /// <summary>Declared format.</summary>
    public TableFormat Format { get; init; } = TableFormat.Auto;

    /// <summary>xlsx only: sheet name; null or empty means the first visible sheet.</summary>
    public string? Sheet { get; init; }

    /// <summary>Row number (1-based) holding the column names; 0 means no header. 0 to 100.</summary>
    public int HeaderRow { get; init; } = 1;

    /// <summary>CSV only: the delimiter.</summary>
    public TableDelimiter Delimiter { get; init; } = TableDelimiter.Auto;

    /// <summary>CSV only: the text encoding.</summary>
    public TableEncoding Encoding { get; init; } = TableEncoding.Auto;

    /// <summary>Declared column types (at most 200).</summary>
    public IReadOnlyList<ColumnTypeDeclaration> ColumnTypes { get; init; } = Array.Empty<ColumnTypeDeclaration>();

    /// <summary>How text becomes a number.</summary>
    public TableDecimalSeparator DecimalSeparator { get; init; } = TableDecimalSeparator.Dot;

    /// <summary>Optional exact .NET date format (invariant culture); null or empty means ISO 8601 only.</summary>
    public string? DateFormat { get; init; }

    /// <summary>Optional list of columns to keep (field names or header texts), in this order; empty keeps every column.</summary>
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();

    /// <summary>Maximum data rows, 1 to 500.</summary>
    public int MaxRows { get; init; } = TableReadLimits.MaxRowsCeiling;

    /// <summary>What to do with more data rows than MaxRows.</summary>
    public TableIfMoreRows IfMoreRows { get; init; } = TableIfMoreRows.Fail;

    /// <summary>What to do with a row that has a problem.</summary>
    public TableOnBadRow OnBadRow { get; init; } = TableOnBadRow.Fail;

    /// <summary>A row whose cells are all empty is left out (true) or kept with nulls (false).</summary>
    public bool SkipEmptyRows { get; init; } = true;

    /// <summary>
    /// Checks the typed values against the platform rules and returns plain messages (empty when valid).
    /// Steps: 1) HeaderRow 0..100; 2) MaxRows 1..500; 3) DateFormat length and character set; 4) ColumnTypes and Columns line counts, names not empty, no Mixed.
    /// </summary>
    /// <returns>The messages, in a stable order.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (HeaderRow < 0 || HeaderRow > TableReadLimits.MaxHeaderRow)
            errors.Add("Header row must be a whole number from 0 to 100.");
        if (MaxRows < 1 || MaxRows > TableReadLimits.MaxRowsCeiling)
            errors.Add("Max rows must be a whole number from 1 to 500.");
        if (!string.IsNullOrEmpty(DateFormat))
        {
            bool ok = DateFormat.Length <= TableReadLimits.MaxDateFormatLength;
            foreach (char c in DateFormat) ok &= "dMyHhmsTf/-.: ".IndexOf(c) >= 0;
            if (!ok) errors.Add("Date format may use only d, M, y, H, h, m, s, f, T and / - . : and spaces, at most 40 characters.");
        }
        if (ColumnTypes.Count > TableReadLimits.MaxOptionLines) errors.Add("Column types has more than 200 lines.");
        if (Columns.Count > TableReadLimits.MaxOptionLines) errors.Add("Columns has more than 200 lines.");
        foreach (var ct in ColumnTypes)
        {
            if (string.IsNullOrWhiteSpace(ct.Name)) errors.Add("Column type: a line has no column name.");
            else if (ct.Type == TableColumnType.Mixed) errors.Add(string.Create(CultureInfo.InvariantCulture, $"Column type: choose a type for '{TableTextSanitizer.Clean(ct.Name, 40)}'."));
        }
        foreach (var c in Columns)
            if (string.IsNullOrWhiteSpace(c)) { errors.Add("Columns: a line has no column name."); break; }
        return errors;
    }
}
