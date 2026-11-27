// File: TableAssembler.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the one place that turns raw rows (from CSV or xlsx) into the table of the brief: header row and field names (D1, D2), column selection,
// declared and natural types (D3), empty-row skipping, bad rows (fail or skip, D4), the MaxRows rule and the truncated flag.
// Rules: pure; it stops enumerating the source as soon as the table is complete (reading stops at the MaxRows+1-th data row, SE-T09); cells of
// columns that are not kept are not converted, so a problem in a dropped column never fails a row.
using System.Globalization;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Builds a <see cref="TableReadResult"/> from a raw source.</summary>
internal static class TableAssembler
{
    /// <summary>
    /// Assembles the table.
    /// Steps: 1) enumerate the source lazily; 2) rows before HeaderRow are ignored, the header row defines headers, width and field names (no header: the
    /// first row with data defines the width and names are column1, column2, ...); 3) resolve Columns and ColumnTypes against headers and fields
    /// (COLUMN_UNKNOWN); 4) for each data row: skip empty rows, apply the MaxRows rule, check the width (ROW_COLUMN_COUNT), convert the kept cells;
    /// 5) a bad row fails the read or is listed in skipped (at most 100 listed, exact count); 6) derive each column's type; 7) return the result.
    /// </summary>
    /// <param name="source">The raw source.</param>
    /// <param name="o">The validated options.</param>
    /// <returns>The table result.</returns>
    public static TableReadResult Assemble(IRawTableSource source, TableReadOptions o)
    {
        int hdr = o.HeaderRow;
        bool xlsx = source.IsXlsx;
        string[] headers = Array.Empty<string>();
        string[] fields = Array.Empty<string>();
        int width = 0;
        bool ready = false;
        int[] keep = Array.Empty<int>();
        TableColumnType?[] declared = Array.Empty<TableColumnType?>();
        int[] flags = Array.Empty<int>();
        var rows = new List<TableRowData>();
        var skipped = new List<SkippedRow>();
        int skippedCount = 0;
        bool truncated = false;
        bool sawAnyRow = false;
        var pendingEmpty = new List<int>();

        foreach (var row in source.Rows(!o.SkipEmptyRows))
        {
            sawAnyRow = true;
            if (hdr > 0 && row.RowNumber < hdr) continue;

            if (hdr > 0 && !ready)
            {
                if (row.RowNumber > hdr) throw HeaderMissingEmpty(hdr);
                (headers, fields, width) = ReadHeader(row, hdr, xlsx, source.DateSystem);
                Prepare(o, headers, fields, width, out keep, out declared);
                flags = new int[keep.Length];
                ready = true;
                continue;
            }

            bool empty = row.IsEmpty;
            if (empty && o.SkipEmptyRows) continue;

            if (!ready)
            {
                // No header (HeaderRow = 0): the first row with data defines the width. Empty rows kept before it wait here.
                if (empty)
                {
                    if (rows.Count + pendingEmpty.Count >= o.MaxRows) { truncated = OverflowOrThrow(o); break; }
                    pendingEmpty.Add(row.RowNumber);
                    continue;
                }
                if (row.Width > TableReadLimits.MaxColumns) throw TooManyColumns();
                width = row.Width;
                headers = new string[width]; fields = new string[width];
                for (int i = 0; i < width; i++) { headers[i] = "column" + (i + 1).ToString(CultureInfo.InvariantCulture); fields[i] = headers[i]; }
                Prepare(o, headers, fields, width, out keep, out declared);
                flags = new int[keep.Length];
                ready = true;
                foreach (int pr in pendingEmpty) rows.Add(new TableRowData(pr, new TableValue[keep.Length]));
                pendingEmpty.Clear();
            }

            if (rows.Count >= o.MaxRows)
            {
                truncated = OverflowOrThrow(o);
                break;
            }

            if (row.Width > width)
            {
                string msg = row.Width > TableReadLimits.MaxColumns
                    ? string.Create(CultureInfo.InvariantCulture, $"Row {row.RowNumber} has more than {TableReadLimits.MaxColumns} columns; the header has {width}.")
                    : string.Create(CultureInfo.InvariantCulture, $"Row {row.RowNumber} has {row.Width} columns; the header has {width}.");
                Bad(o, skipped, ref skippedCount, row.RowNumber, TableReadCodes.RowColumnCount, msg, null);
                continue;
            }

            var values = new TableValue[keep.Length];
            string? badCode = null, badMsg = null; int badCol = 0;
            for (int k = 0; k < keep.Length; k++)
            {
                int src = keep[k];
                RawCell cell = src < row.Cells.Length ? row.Cells[src] : RawCell.Empty;
                bool ok = declared[src] is TableColumnType d
                    ? CellTypeConverter.TryDeclared(cell, d, o, source.DateSystem, out values[k], out var problem)
                    : CellTypeConverter.TryNatural(cell, source.DateSystem, out values[k], out problem);
                if (!ok)
                {
                    badCode = problem.Code;
                    badMsg = Describe(problem, row.RowNumber, src, fields[src], xlsx);
                    badCol = src + 1;
                    break;
                }
            }
            if (badCode is not null)
            {
                Bad(o, skipped, ref skippedCount, row.RowNumber, badCode, badMsg!, badCol);
                continue;
            }
            for (int k = 0; k < values.Length; k++) flags[k] |= FlagOf(values[k].Kind);
            rows.Add(new TableRowData(row.RowNumber, values));
        }

        if (!ready)
        {
            if (xlsx && !sawAnyRow) throw TableReadCodes.SheetEmptyFor(source.Facts.Sheet ?? string.Empty);
            if (hdr > 0) throw HeaderMissingBeyondEnd(hdr);
            // HeaderRow = 0 and nothing but empty rows (or nothing at all): an empty table.
            foreach (int pr in pendingEmpty) rows.Add(new TableRowData(pr, Array.Empty<TableValue>()));
        }

        var columns = new List<TableColumn>(keep.Length);
        for (int k = 0; k < keep.Length; k++)
        {
            int src = keep[k];
            columns.Add(new TableColumn(fields[src], headers[src], declared[src] ?? NaturalType(flags[k]), src + 1));
        }
        return TableReadResult.Ok(columns, rows, truncated, skipped, skippedCount, source.Facts);
    }

    /// <summary>
    /// Applies the IfMoreRows rule once the row limit is reached and another data row exists.
    /// </summary>
    /// <param name="o">The options.</param>
    /// <returns>True when the table is cut (TakeFirst); throws TABLE_TOO_MANY_ROWS otherwise.</returns>
    private static bool OverflowOrThrow(TableReadOptions o)
    {
        if (o.IfMoreRows == TableIfMoreRows.TakeFirst) return true;
        throw TableReadCodes.TooManyRows(o.MaxRows);
    }

    /// <summary>
    /// Reads the header row into header texts and field names.
    /// Steps: 1) more than 200 columns is TABLE_TOO_MANY_COLUMNS; 2) a row without names is HEADER_ROW_MISSING; 3) each header cell becomes text (a problem
    /// cell fails the read); 4) an empty cell between named ones is HEADER_EMPTY; 5) build the field names.
    /// </summary>
    private static (string[] headers, string[] fields, int width) ReadHeader(RawRow row, int hdr, bool xlsx, DateSystem system)
    {
        if (row.Width > TableReadLimits.MaxColumns) throw TooManyColumns();
        if (row.Width == 0) throw HeaderMissingEmpty(hdr);
        var headers = new string[row.Width];
        for (int i = 0; i < row.Width; i++)
        {
            RawCell c = i < row.Cells.Length ? row.Cells[i] : RawCell.Empty;
            string text;
            switch (c.Kind)
            {
                case RawKind.Empty: text = string.Empty; break;
                case RawKind.Text: case RawKind.IsoDate: case RawKind.IsoDateTime: text = (c.Text ?? string.Empty).Trim(); break;
                case RawKind.Number: text = c.Number.ToString("R", CultureInfo.InvariantCulture); break;
                case RawKind.Boolean: text = c.Number != 0 ? "true" : "false"; break;
                case RawKind.DateSerial:
                    if (!ExcelDateConverter.TryFormat(c.Number, system, out _, out text))
                        throw new TableReadException(TableReadCodes.CellDateInvalid, Describe(new CellProblem(TableReadCodes.CellDateInvalid, null), row.RowNumber, i, string.Empty, xlsx), row.RowNumber, i + 1);
                    break;
                default:
                    throw new TableReadException(c.ProblemCode ?? TableReadCodes.FileInvalid,
                        Describe(new CellProblem(c.ProblemCode ?? TableReadCodes.CellTypeMismatch, c.Text), row.RowNumber, i, string.Empty, xlsx), row.RowNumber, i + 1);
            }
            if (text.Length == 0)
                throw new TableReadException(TableReadCodes.HeaderEmpty,
                    string.Create(CultureInfo.InvariantCulture, $"Column {i + 1} ({ColumnLetters.ToLetters(i + 1)}) has no name in the header row {hdr}. Name it or set Header row to 0."),
                    hdr, i + 1);
            headers[i] = text;
        }
        return (headers, FieldNameRule.Build(headers), row.Width);
    }

    /// <summary>
    /// Resolves the Columns and ColumnTypes options against the headers and fields.
    /// Steps: 1) a name matches an exact header text first, then a field name case-insensitively; 2) an unknown name is COLUMN_UNKNOWN; 3) Columns
    /// gives the kept source indexes in order (duplicates ignored), empty means all.
    /// </summary>
    private static void Prepare(TableReadOptions o, string[] headers, string[] fields, int width, out int[] keep, out TableColumnType?[] declared)
    {
        int Find(string name)
        {
            for (int i = 0; i < headers.Length; i++) if (string.Equals(headers[i], name, StringComparison.Ordinal)) return i;
            for (int i = 0; i < fields.Length; i++) if (string.Equals(fields[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
        var keepList = new List<int>();
        if (o.Columns.Count == 0) for (int i = 0; i < width; i++) keepList.Add(i);
        else
        {
            foreach (var raw in o.Columns)
            {
                string name = raw.Trim();
                int idx = Find(name);
                if (idx < 0) throw TableReadCodes.UnknownColumn("Columns", name, fields);
                if (!keepList.Contains(idx)) keepList.Add(idx);
            }
        }
        var decl = new TableColumnType?[width];
        foreach (var ct in o.ColumnTypes)
        {
            string name = ct.Name.Trim();
            int idx = Find(name);
            if (idx < 0) throw TableReadCodes.UnknownColumn("ColumnTypes", name, fields);
            decl[idx] = ct.Type;
        }
        keep = keepList.ToArray();
        declared = decl;
    }

    /// <summary>
    /// Records a bad row: fails the read (OnBadRow = fail) or lists it (skip; at most 100 listed, the count is exact).
    /// </summary>
    private static void Bad(TableReadOptions o, List<SkippedRow> skipped, ref int skippedCount, int rowNumber, string code, string message, int? column)
    {
        if (o.OnBadRow == TableOnBadRow.Fail) throw new TableReadException(code, message, rowNumber, column);
        skippedCount++;
        if (skipped.Count < TableReadLimits.MaxSkippedListed) skipped.Add(new SkippedRow(rowNumber, code, message));
    }

    /// <summary>
    /// The plain message of a cell problem. In xlsx the message names the cell (D12); in CSV the row and column number. Mismatches name the row and field.
    /// </summary>
    private static string Describe(CellProblem p, int row, int srcIndex, string field, bool xlsx)
    {
        string where = xlsx ? "Cell " + ColumnLetters.Reference(srcIndex + 1, row)
                            : string.Create(CultureInfo.InvariantCulture, $"Row {row}, column {srcIndex + 1}");
        switch (p.Code)
        {
            case TableReadCodes.CellTooLong: return where + " is longer than 32,767 characters.";
            case TableReadCodes.CellErrorValue: return $"{where} holds a spreadsheet error ({p.Excerpt}).";
            case TableReadCodes.CellFormulaNoValue: return where + " is a formula with no saved value. Open the file in Excel and save it again.";
            case TableReadCodes.CellDateInvalid: return where + " holds a date that is not valid.";
            default:
                string what = p.Expected switch
                {
                    TableColumnType.Number => "a number",
                    TableColumnType.Integer => "a whole number",
                    TableColumnType.Boolean => "a boolean (true, false, yes, no, 1 or 0)",
                    TableColumnType.Date => "a date",
                    TableColumnType.Datetime => "a date and time",
                    _ => "a valid value"
                };
                string col = string.IsNullOrEmpty(field) ? (srcIndex + 1).ToString(CultureInfo.InvariantCulture) : field;
                return $"Row {row}, column {col}: '{p.Excerpt}' is not {what}.";
        }
    }

    /// <summary>The TABLE_TOO_MANY_COLUMNS exception.</summary>
    private static TableReadException TooManyColumns() =>
        new(TableReadCodes.TableTooManyColumns, "The table has more than 200 columns; this step reads at most 200.");

    /// <summary>HEADER_ROW_MISSING: the header row lies beyond the end of the data.</summary>
    private static TableReadException HeaderMissingBeyondEnd(int hdr) =>
        new(TableReadCodes.HeaderRowMissing, string.Create(CultureInfo.InvariantCulture,
            $"The header row {hdr} is beyond the end of the data. Set Header row to the row that holds the column names."), hdr, null);

    /// <summary>HEADER_ROW_MISSING: the header row exists but holds no names.</summary>
    private static TableReadException HeaderMissingEmpty(int hdr) =>
        new(TableReadCodes.HeaderRowMissing, string.Create(CultureInfo.InvariantCulture,
            $"The header row {hdr} holds no column names. Set Header row to the row that holds the column names, or to 0."), hdr, null);

    /// <summary>Bit flag of a value kind for natural type tracking.</summary>
    private static int FlagOf(TableValueKind k) => k switch
    {
        TableValueKind.Text => 1, TableValueKind.Number => 2, TableValueKind.Integer => 4,
        TableValueKind.Boolean => 8, TableValueKind.Date => 16, TableValueKind.DateTime => 32, _ => 0
    };

    /// <summary>The natural type of a column from the kinds seen: none or text = Text, one other kind = that kind, several = Mixed.</summary>
    private static TableColumnType NaturalType(int flags) => flags switch
    {
        0 or 1 => TableColumnType.Text, 2 => TableColumnType.Number, 4 => TableColumnType.Integer,
        8 => TableColumnType.Boolean, 16 => TableColumnType.Date, 32 => TableColumnType.Datetime, _ => TableColumnType.Mixed
    };
}
