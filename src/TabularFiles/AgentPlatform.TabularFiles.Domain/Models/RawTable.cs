// File: RawTable.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the internal raw form that both readers (CSV and xlsx) produce and the one TableAssembler consumes: a lazily enumerated sequence of raw rows,
// each a short array of raw cells. Raw cells keep the source kind (text, number, date serial, ...) so declared and natural typing happen in one place.
// Rules: internal; a row holds at most 200 materialised cells; Width is the last non-empty column + 1 (201 means "more than 200 columns hold data").

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The source kind of a raw cell.</summary>
internal enum RawKind : byte
{
    /// <summary>No value.</summary>
    Empty,
    /// <summary>Text.</summary>
    Text,
    /// <summary>A finite number.</summary>
    Number,
    /// <summary>A boolean (Number is 1 or 0).</summary>
    Boolean,
    /// <summary>A number in a date-formatted cell (an Excel serial).</summary>
    DateSerial,
    /// <summary>An ISO date already formatted yyyy-MM-dd (xlsx t="d").</summary>
    IsoDate,
    /// <summary>An ISO date and time already formatted yyyy-MM-ddTHH:mm:ss (xlsx t="d").</summary>
    IsoDateTime,
    /// <summary>A cell problem; ProblemCode names it and Text holds a short excerpt.</summary>
    Problem
}

/// <summary>One raw cell.</summary>
internal readonly struct RawCell
{
    /// <summary>The kind.</summary>
    public RawKind Kind { get; }
    /// <summary>The text (Text, Iso kinds, Problem excerpt).</summary>
    public string? Text { get; }
    /// <summary>The number (Number, DateSerial, Boolean).</summary>
    public double Number { get; }
    /// <summary>The problem code when Kind is Problem.</summary>
    public string? ProblemCode { get; }

    /// <summary>Creates a raw cell.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="text">The text.</param>
    /// <param name="number">The number.</param>
    /// <param name="problemCode">The problem code.</param>
    public RawCell(RawKind kind, string? text, double number, string? problemCode = null)
    {
        Kind = kind; Text = text; Number = number; ProblemCode = problemCode;
    }

    /// <summary>The empty cell.</summary>
    public static RawCell Empty => default;

    /// <summary>Builds a text cell.</summary>
    /// <param name="t">The text.</param>
    /// <returns>The cell.</returns>
    public static RawCell OfText(string t) => new(RawKind.Text, t, 0);

    /// <summary>Builds a problem cell.</summary>
    /// <param name="code">The problem code.</param>
    /// <param name="excerpt">A short excerpt of the cell, or null.</param>
    /// <returns>The cell.</returns>
    public static RawCell OfProblem(string code, string? excerpt = null) => new(RawKind.Problem, excerpt, 0, code);
}

/// <summary>One raw row.</summary>
internal sealed class RawRow
{
    private static readonly RawCell[] NoCells = Array.Empty<RawCell>();

    /// <summary>The source row number.</summary>
    public int RowNumber { get; }
    /// <summary>The materialised cells (at most 200).</summary>
    public RawCell[] Cells { get; }
    /// <summary>The last non-empty column + 1; 201 means data exists beyond column 200.</summary>
    public int Width { get; }

    /// <summary>Creates a raw row.</summary>
    /// <param name="rowNumber">The row number.</param>
    /// <param name="cells">The cells.</param>
    /// <param name="width">The width.</param>
    public RawRow(int rowNumber, RawCell[] cells, int width)
    {
        RowNumber = rowNumber; Cells = cells; Width = width;
    }

    /// <summary>Creates an empty row (a gap row).</summary>
    /// <param name="rowNumber">The row number.</param>
    /// <returns>The row.</returns>
    public static RawRow Blank(int rowNumber) => new(rowNumber, NoCells, 0);

    /// <summary>True when every cell is empty and nothing lies beyond column 200.</summary>
    public bool IsEmpty => Width == 0;
}

/// <summary>The Excel date system of a workbook.</summary>
internal enum DateSystem
{
    /// <summary>1900 (serial 1 = 1900-01-01, with the 1900 leap-year bug).</summary>
    D1900,
    /// <summary>1904 (serial 0 = 1904-01-01).</summary>
    D1904
}

/// <summary>A readable table source: file facts known up front and a lazy row sequence.</summary>
internal interface IRawTableSource
{
    /// <summary>The facts (format, sheet, delimiter, encoding, date system).</summary>
    TableFileFacts Facts { get; }
    /// <summary>The date system for date serials (CSV: unused).</summary>
    DateSystem DateSystem { get; }
    /// <summary>True for xlsx: messages name cells like D12.</summary>
    bool IsXlsx { get; }
    /// <summary>Enumerates the raw rows lazily; disposing the enumerator stops the read.</summary>
    /// <param name="emitGapRows">xlsx only: yield implicit empty rows between row elements (SkipEmptyRows = false).</param>
    /// <returns>The rows in source order.</returns>
    IEnumerable<RawRow> Rows(bool emitGapRows);
}
