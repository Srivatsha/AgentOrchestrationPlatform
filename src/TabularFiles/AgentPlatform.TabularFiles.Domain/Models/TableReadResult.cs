// File: TableReadResult.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the typed result of one read: either a table (columns, rows as ordered typed cells, skipped rows, file facts) or a coded failure.
// Rules: pure data. A failure is {Code, Message, Row?, Column?} with the fixed wording of TableReadCodes; it never carries library exception text.

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The kind of one value in a row.</summary>
public enum TableValueKind
{
    /// <summary>An empty cell (JSON null).</summary>
    Null,
    /// <summary>Text.</summary>
    Text,
    /// <summary>A finite double.</summary>
    Number,
    /// <summary>A whole number (declared integer).</summary>
    Integer,
    /// <summary>true or false (Number holds 1 or 0).</summary>
    Boolean,
    /// <summary>A date; Text holds yyyy-MM-dd.</summary>
    Date,
    /// <summary>A date and time; Text holds yyyy-MM-ddTHH:mm:ss.</summary>
    DateTime
}

/// <summary>One typed value. Text carries the text, date and datetime forms; Number carries numbers, integers and booleans.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The text for Text, Date and DateTime kinds.</param>
/// <param name="Number">The number for Number and Integer kinds (1 or 0 for Boolean).</param>
public readonly record struct TableValue(TableValueKind Kind, string? Text, double Number)
{
    /// <summary>The null value.</summary>
    public static TableValue Null => new(TableValueKind.Null, null, 0);

    /// <summary>Builds a text value.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The value.</returns>
    public static TableValue OfText(string text) => new(TableValueKind.Text, text, 0);
}

/// <summary>One output column.</summary>
/// <param name="Field">The binding-safe field name.</param>
/// <param name="Header">The header text (or column1, column2, ... without a header).</param>
/// <param name="Type">The declared type, else the natural type, else Mixed.</param>
/// <param name="Index">The 1-based column number in the source.</param>
public sealed record TableColumn(string Field, string Header, TableColumnType Type, int Index);

/// <summary>One output row: the source row number and the values aligned with <see cref="TableReadResult.Columns"/>.</summary>
/// <param name="RowNumber">The source row number (sheet row for xlsx, record number counting the header for CSV).</param>
/// <param name="Values">The values, one per output column.</param>
public sealed record TableRowData(int RowNumber, TableValue[] Values);

/// <summary>A row that was left out (OnBadRow = skip).</summary>
/// <param name="Row">The source row number.</param>
/// <param name="Code">The row problem code.</param>
/// <param name="Message">The plain message.</param>
public sealed record SkippedRow(int Row, string Code, string Message);

/// <summary>A sheet of a workbook.</summary>
/// <param name="Name">The (sanitised) sheet name.</param>
/// <param name="Hidden">True when the sheet is hidden or very hidden.</param>
public sealed record SheetInfo(string Name, bool Hidden);

/// <summary>Facts about the file, shown in the output `file` object.</summary>
/// <param name="Format">csv or xlsx.</param>
/// <param name="SizeBytes">The stored size.</param>
/// <param name="Sheet">xlsx: the sheet read.</param>
/// <param name="Sheets">xlsx: all sheets in tab order (empty for CSV).</param>
/// <param name="Delimiter">CSV: comma, semicolon, tab or pipe.</param>
/// <param name="Encoding">CSV: utf-8, utf-16 or windows-1252.</param>
/// <param name="DateSystem">xlsx: 1900 or 1904.</param>
public sealed record TableFileFacts(string Format, long SizeBytes, string? Sheet, IReadOnlyList<SheetInfo> Sheets, string? Delimiter, string? Encoding, string? DateSystem);

/// <summary>A coded failure of the whole read.</summary>
/// <param name="Code">The stable code (TableReadCodes).</param>
/// <param name="Message">The fixed plain text.</param>
/// <param name="Row">The source row, when the failure is about a row.</param>
/// <param name="Column">The 1-based column, when the failure is about a column.</param>
public sealed record TableFailure(string Code, string Message, int? Row, int? Column);

/// <summary>The result of one read: a table or a failure.</summary>
public sealed class TableReadResult
{
    /// <summary>True when a table was read.</summary>
    public bool Succeeded => Failure is null;

    /// <summary>The failure, null on success.</summary>
    public TableFailure? Failure { get; private init; }

    /// <summary>The output columns (empty on failure).</summary>
    public IReadOnlyList<TableColumn> Columns { get; private init; } = Array.Empty<TableColumn>();

    /// <summary>The output rows (empty on failure).</summary>
    public IReadOnlyList<TableRowData> Rows { get; private init; } = Array.Empty<TableRowData>();

    /// <summary>True when more data rows existed and IfMoreRows = TakeFirst cut the table.</summary>
    public bool Truncated { get; private init; }

    /// <summary>At most 100 skipped rows.</summary>
    public IReadOnlyList<SkippedRow> Skipped { get; private init; } = Array.Empty<SkippedRow>();

    /// <summary>The exact number of skipped rows.</summary>
    public int SkippedCount { get; private init; }

    /// <summary>The file facts (null on failure).</summary>
    public TableFileFacts? File { get; private init; }

    /// <summary>Builds a successful result.</summary>
    /// <param name="columns">The columns.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="truncated">Whether the table was cut.</param>
    /// <param name="skipped">The listed skipped rows.</param>
    /// <param name="skippedCount">The exact skipped count.</param>
    /// <param name="file">The file facts.</param>
    /// <returns>The result.</returns>
    public static TableReadResult Ok(IReadOnlyList<TableColumn> columns, IReadOnlyList<TableRowData> rows, bool truncated, IReadOnlyList<SkippedRow> skipped, int skippedCount, TableFileFacts file)
        => new() { Columns = columns, Rows = rows, Truncated = truncated, Skipped = skipped, SkippedCount = skippedCount, File = file };

    /// <summary>Builds a failed result.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns>The result.</returns>
    public static TableReadResult Fail(TableFailure failure) => new() { Failure = failure };
}
