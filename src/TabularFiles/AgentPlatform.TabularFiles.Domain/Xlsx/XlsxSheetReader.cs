// File: XlsxSheetReader.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: streams one worksheet part into raw rows with an XmlReader (brief D3, D6; TF-C11, SE-T07, SE-T09). Cached values only: a formula (`f`) is never
// evaluated, only `v` is used; a formula without a value is a CELL_FORMULA_NO_VALUE problem cell. Cell types: n/no type (number, or date serial when the
// style is a date format), s (shared string), inlineStr (rich runs, rPh ignored), str, b, e (error value problem), d (ISO date).
// Rules: `row r` and cell references strictly increase (else FILE_INVALID); references beyond XFD or row 1,048,576 are FILE_INVALID; cells beyond column 200
// are never materialised (a non-empty one marks the row as wider than 200); implicit gap rows are counted, never allocated (only yielded when asked, one
// at a time); at most 100,000 row elements (plus yielded gap rows) are scanned, then TABLE_TOO_MANY_ROWS; `dimension`, `spans` and `cols` never size anything;
// the deadline token is checked at least every 1,024 cells and inside every counting-stream Read.
using System.Globalization;
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Reads worksheet rows.</summary>
internal sealed class XlsxSheetReader
{
    private static readonly string[] IsoFormats =
    {
        "yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"
    };

    private static readonly string[] KnownErrors =
    {
        "#DIV/0!", "#N/A", "#NAME?", "#NULL!", "#NUM!", "#REF!", "#VALUE!", "#GETTING_DATA", "#SPILL!", "#CALC!"
    };

    private readonly Func<XmlReader> _open;
    private readonly XlsxStyles _styles;
    private readonly SharedStringTable _strings;
    private readonly int _maxRows;
    private readonly CancellationToken _ct;
    private long _cellCounter;

    /// <summary>Creates the reader.</summary>
    /// <param name="open">Opens the hardened sheet XmlReader (called once, when enumeration starts).</param>
    /// <param name="styles">The date-style table.</param>
    /// <param name="strings">The shared strings.</param>
    /// <param name="maxRows">MaxRows, used in the TABLE_TOO_MANY_ROWS text.</param>
    /// <param name="ct">The deadline token.</param>
    public XlsxSheetReader(Func<XmlReader> open, XlsxStyles styles, SharedStringTable strings, int maxRows, CancellationToken ct)
    {
        _open = open; _styles = styles; _strings = strings; _maxRows = maxRows; _ct = ct;
    }

    /// <summary>
    /// Enumerates the rows of the sheet lazily.
    /// Steps: 1) find sheetData at depth 1; 2) for each `row` read its cells; 3) when gap rows are wanted, yield an empty row for every missing row number
    /// between the previous row and this one; 4) count every yielded row against the 100,000 scan cap; 5) disposing the enumerator disposes the reader, so
    /// reading stops where the consumer stops.
    /// </summary>
    /// <param name="emitGapRows">Yield implicit empty rows (SkipEmptyRows = false).</param>
    /// <returns>The rows in row order.</returns>
    public IEnumerable<RawRow> Rows(bool emitGapRows)
    {
        using var xr = _open();
        int lastRow = 0;
        int scanned = 0;
        bool found = false;
        while (xr.Read())
        {
            if (xr.NodeType == XmlNodeType.Element && xr.Depth == 1 && xr.LocalName == "sheetData") { found = true; break; }
        }
        if (!found || xr.IsEmptyElement) yield break;
        int sdDepth = xr.Depth;
        xr.Read();
        while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == sdDepth))
        {
            if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "row")
            {
                RawRow row = ReadRow(xr, lastRow);
                if (emitGapRows)
                {
                    for (int g = lastRow + 1; g < row.RowNumber; g++)
                    {
                        CountScan(ref scanned);
                        yield return RawRow.Blank(g);
                    }
                }
                lastRow = row.RowNumber;
                CountScan(ref scanned);
                yield return row;
            }
            else if (xr.NodeType == XmlNodeType.Element) xr.Skip();
            else xr.Read();
        }
    }

    /// <summary>Counts one scanned row against the cap (TABLE_TOO_MANY_ROWS) and checks the deadline.</summary>
    private void CountScan(ref int scanned)
    {
        scanned++;
        if (scanned > TableReadLimits.MaxScannedRows) throw TableReadCodes.TooManyRows(_maxRows);
        if ((scanned & 255) == 0) _ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Reads one `row` element (the reader ends after its end tag).
    /// Steps: 1) the row number from `r` (or previous + 1), strictly increasing and within 1..1,048,576; 2) read each `c`; 3) build the row with its width.
    /// </summary>
    private RawRow ReadRow(XmlReader xr, int lastRow)
    {
        string? rAttr = xr.GetAttribute("r");
        int rowNum;
        if (rAttr is null) rowNum = lastRow + 1;
        else if (!int.TryParse(rAttr, NumberStyles.None, CultureInfo.InvariantCulture, out rowNum)) throw TableReadCodes.Invalid("a row has an invalid number");
        if (rowNum < 1 || rowNum > TableReadLimits.MaxExcelRow || rowNum <= lastRow) throw TableReadCodes.Invalid("rows are out of order or out of range");

        if (xr.IsEmptyElement) { xr.Read(); return RawRow.Blank(rowNum); }
        int depth = xr.Depth;
        var cells = new List<RawCell>();
        int width = 0, lastCol = 0;
        bool overflow = false;
        xr.Read();
        while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == depth))
        {
            if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "c") ReadCell(xr, rowNum, ref lastCol, cells, ref width, ref overflow);
            else if (xr.NodeType == XmlNodeType.Element) xr.Skip();
            else xr.Read();
        }
        if (!xr.EOF) xr.Read();
        return new RawRow(rowNum, cells.ToArray(), overflow ? TableReadLimits.MaxColumns + 1 : width);
    }

    /// <summary>
    /// Reads one `c` element.
    /// Steps: 1) the column from `r` (cell row must equal the row's) or previous + 1, strictly increasing; 2) the style index; 3) collect `v`, `f` and
    /// `is` (bounded); 4) build the raw cell by its type; 5) cells at column 201 or beyond are never stored (non-empty ones mark the row wide); 6) gap
    /// cells before it are filled with empties.
    /// </summary>
    private void ReadCell(XmlReader xr, int rowNum, ref int lastCol, List<RawCell> cells, ref int width, ref bool overflow)
    {
        if ((++_cellCounter & 1023) == 0) _ct.ThrowIfCancellationRequested();
        string? r = xr.GetAttribute("r");
        string? t = xr.GetAttribute("t");
        string? sAttr = xr.GetAttribute("s");
        int col;
        if (r is null) col = lastCol + 1;
        else if (!ColumnLetters.TryParse(r, out col, out int cellRow) || cellRow != rowNum) throw TableReadCodes.Invalid("a cell has an invalid reference");
        if (col <= lastCol || col > TableReadLimits.MaxExcelColumn) throw TableReadCodes.Invalid("cells are out of order or out of range");
        lastCol = col;

        bool isDate = false;
        if (sAttr is not null)
        {
            if (!int.TryParse(sAttr, NumberStyles.None, CultureInfo.InvariantCulture, out int s)) throw TableReadCodes.Invalid("a cell has an invalid style");
            isDate = _styles.IsDate(s);
        }
        else if (_styles.Count > 0) isDate = _styles.IsDate(0);

        string? v = null; bool vLong = false, hasF = false, hasIs = false, inlLong = false; string inl = string.Empty;
        if (xr.IsEmptyElement) xr.Read();
        else
        {
            int depth = xr.Depth;
            xr.Read();
            while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == depth))
            {
                if (xr.NodeType != XmlNodeType.Element) { xr.Read(); continue; }
                switch (xr.LocalName)
                {
                    case "v":
                        v = XlsxXml.ReadText(xr, TableReadLimits.MaxCellChars, out int counted);
                        vLong = counted > TableReadLimits.MaxCellChars;
                        break;
                    case "f": hasF = true; xr.Skip(); break;
                    case "is": hasIs = true; inl = XlsxXml.ReadRichString(xr, out inlLong, out _); break;
                    default: xr.Skip(); break;
                }
            }
            if (!xr.EOF) xr.Read();
        }

        bool nonEmpty = !string.IsNullOrEmpty(v) || hasF || (hasIs && (inlLong || inl.Length > 0));
        if (col - 1 >= TableReadLimits.MaxColumns)
        {
            if (nonEmpty) { overflow = true; }
            return;
        }
        RawCell cell = MakeCell(t, v, vLong, hasF, hasIs, inl, inlLong, isDate);
        while (cells.Count < col - 1) cells.Add(RawCell.Empty);
        cells.Add(cell);
        if (cell.Kind != RawKind.Empty) width = col;
    }

    /// <summary>
    /// Builds the raw cell from the collected pieces by the cell type `t`.
    /// Steps: 1) no value: empty, or CELL_FORMULA_NO_VALUE when a formula exists; 2) too long: CELL_TOO_LONG; 3) per type: n (finite number, date serial when
    /// the style is a date), s (shared string by index), str, inlineStr, b, e, d; 4) an unknown type is FILE_INVALID.
    /// </summary>
    private RawCell MakeCell(string? t, string? v, bool vLong, bool hasF, bool hasIs, string inl, bool inlLong, bool isDate)
    {
        RawCell NoValue() => hasF ? RawCell.OfProblem(TableReadCodes.CellFormulaNoValue) : RawCell.Empty;
        switch (t)
        {
            case null:
            case "n":
                if (string.IsNullOrEmpty(v)) return NoValue();
                if (vLong) return RawCell.OfProblem(TableReadCodes.CellTooLong);
                if (!double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
                    return RawCell.OfProblem(TableReadCodes.CellTypeMismatch, TableTextSanitizer.Clean(v, 40));
                return new RawCell(isDate ? RawKind.DateSerial : RawKind.Number, null, d);
            case "s":
                if (string.IsNullOrEmpty(v)) return NoValue();
                if (!long.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long idx)) throw TableReadCodes.Invalid("a cell has an invalid shared string index");
                string str = _strings.Get(idx);
                if (ReferenceEquals(str, SharedStringTable.TooLongMarker)) return RawCell.OfProblem(TableReadCodes.CellTooLong);
                return str.Length == 0 ? RawCell.Empty : RawCell.OfText(str);
            case "str":
                if (v is null) return NoValue();
                if (vLong) return RawCell.OfProblem(TableReadCodes.CellTooLong);
                return v.Length == 0 ? RawCell.Empty : RawCell.OfText(XlsxXml.DecodeEscapes(v));
            case "inlineStr":
                if (inlLong) return RawCell.OfProblem(TableReadCodes.CellTooLong);
                if (!hasIs || inl.Length == 0) return NoValue();
                return RawCell.OfText(inl);
            case "b":
                if (string.IsNullOrEmpty(v)) return NoValue();
                string b = v.Trim();
                if (b == "1" || b.Equals("true", StringComparison.OrdinalIgnoreCase)) return new RawCell(RawKind.Boolean, null, 1);
                if (b == "0" || b.Equals("false", StringComparison.OrdinalIgnoreCase)) return new RawCell(RawKind.Boolean, null, 0);
                return RawCell.OfProblem(TableReadCodes.CellTypeMismatch, TableTextSanitizer.Clean(v, 40));
            case "e":
                string e = (v ?? string.Empty).Trim();
                return RawCell.OfProblem(TableReadCodes.CellErrorValue, Array.IndexOf(KnownErrors, e) >= 0 ? e : "#ERROR");
            case "d":
                if (string.IsNullOrEmpty(v)) return NoValue();
                string ds = v.Trim();
                if (!DateTime.TryParseExact(ds, IsoFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return RawCell.OfProblem(TableReadCodes.CellDateInvalid);
                return ds.Contains('T')
                    ? new RawCell(RawKind.IsoDateTime, dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), 0)
                    : new RawCell(RawKind.IsoDate, dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 0);
            default:
                throw TableReadCodes.Invalid("a cell has an unknown type");
        }
    }
}
