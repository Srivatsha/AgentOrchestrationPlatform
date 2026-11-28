// File: CsvTokenizer.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the RFC 4180 record splitter (brief D5, SE-T10, TF-C12): quoted fields, "" escapes, embedded CR, LF and CRLF inside quotes, CRLF or LF or CR
// record ends, a trailing newline or none, a quote inside an unquoted field kept literally, text after a closing quote kept literally.
// Caps: a field is split only up to the 200th column (the 201st is detected and the rest is skipped without allocation; a non-empty one marks the row
// wider than 200); a cell's text beyond 32,767 characters is counted but not buffered (the cell is CELL_TOO_LONG); a record over 1 MiB of characters is a
// whole-file FILE_INVALID (an unterminated quote swallowing the file, never skippable); at most 100,000 records are scanned (TABLE_TOO_MANY_ROWS).
// Rules: the record number counts the header (1-based) and a record that spans lines is one record; the deadline token is checked every 1,024 records.
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Splits a character stream into CSV records.</summary>
internal sealed class CsvTokenizer
{
    private readonly CsvCharSource _src;
    private readonly char _delimiter;
    private readonly int _maxRows;
    private readonly CancellationToken _ct;
    private readonly StringBuilder _field = new();
    private int _recordNo;

    /// <summary>Creates the tokenizer.</summary>
    /// <param name="src">The decoded characters.</param>
    /// <param name="delimiter">The delimiter character.</param>
    /// <param name="maxRows">MaxRows for the scan-cap message.</param>
    /// <param name="ct">The deadline token.</param>
    public CsvTokenizer(CsvCharSource src, char delimiter, int maxRows, CancellationToken ct)
    {
        _src = src; _delimiter = delimiter; _maxRows = maxRows; _ct = ct;
    }

    /// <summary>The number of fields (all of them, including empty and beyond-200 ones) of the last record read.</summary>
    public int LastFieldCount { get; private set; }

    /// <summary>
    /// Reads the next record.
    /// Steps: 1) at the end of the text with nothing read, return false; 2) walk characters: inside quotes everything is text and "" is a quote;
    /// outside, the delimiter ends a field, CR/LF/CRLF ends the record, a quote at the start of a field opens quotes; 3) count characters per record
    /// against 1 MiB; 4) store at most 200 cells, each bounded at 32,767 characters; 5) at the end of text inside quotes fail with FILE_INVALID;
    /// 6) build the row with its last non-empty column.
    /// </summary>
    /// <param name="row">The record as a raw row.</param>
    /// <returns>False at the end of the text.</returns>
    public bool TryReadRecord(out RawRow row)
    {
        row = null!;
        int recordNo = _recordNo + 1;
        var cells = new List<RawCell>();
        _field.Clear();
        long recChars = 0;
        long fieldLen = 0;
        int fieldIndex = 0;
        bool inQuotes = false, atFieldStart = true, beyondNonEmpty = false;

        void EndField()
        {
            if (fieldIndex < TableReadLimits.MaxColumns)
            {
                if (fieldLen > TableReadLimits.MaxCellChars) cells.Add(RawCell.OfProblem(TableReadCodes.CellTooLong));
                else if (fieldLen == 0) cells.Add(RawCell.Empty);
                else cells.Add(RawCell.OfText(_field.ToString()));
            }
            else if (fieldLen > 0) beyondNonEmpty = true;
            fieldIndex++;
            _field.Clear();
            fieldLen = 0;
            atFieldStart = true;
        }

        while (true)
        {
            int ci = _src.Read();
            if (ci < 0)
            {
                if (recChars == 0) return false;
                if (inQuotes) throw UnterminatedQuote(recordNo);
                EndField();
                break;
            }
            recChars++;
            if (recChars > TableReadLimits.MaxCsvRecordChars)
                throw inQuotes ? UnterminatedQuote(recordNo) : TableReadCodes.Invalid($"row {recordNo} is longer than 1 million characters");
            char c = (char)ci;

            if (inQuotes)
            {
                if (c == '"')
                {
                    int next = _src.Read();
                    if (next == '"') { recChars++; Append(c, ref fieldLen, fieldIndex); }
                    else { inQuotes = false; _src.Unread(next); }
                }
                else Append(c, ref fieldLen, fieldIndex);
                continue;
            }

            if (c == _delimiter) { EndField(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r')
                {
                    int next = _src.Read();
                    if (next != '\n') _src.Unread(next);
                }
                EndField();
                break;
            }
            else if (c == '"' && atFieldStart) { inQuotes = true; atFieldStart = false; }
            else { Append(c, ref fieldLen, fieldIndex); atFieldStart = false; }
        }

        _recordNo = recordNo;
        if (recordNo > TableReadLimits.MaxScannedRows) throw TableReadCodes.TooManyRows(_maxRows);
        if ((recordNo & 1023) == 0) _ct.ThrowIfCancellationRequested();

        LastFieldCount = fieldIndex;
        int width = 0;
        for (int i = cells.Count - 1; i >= 0; i--)
            if (cells[i].Kind != RawKind.Empty) { width = i + 1; break; }
        if (beyondNonEmpty) width = TableReadLimits.MaxColumns + 1;
        row = new RawRow(recordNo, cells.ToArray(), width);
        return true;
    }

    /// <summary>Appends a character to the current field when it is a stored column and still within the buffering bound; always counts it.</summary>
    private void Append(char c, ref long fieldLen, int fieldIndex)
    {
        if (fieldIndex < TableReadLimits.MaxColumns && fieldLen <= TableReadLimits.MaxCellChars) _field.Append(c);
        fieldLen++;
    }

    /// <summary>The whole-file FILE_INVALID of a quoted value that never ends.</summary>
    private static TableReadException UnterminatedQuote(int recordNo) =>
        TableReadCodes.Invalid($"a quoted value that starts on row {recordNo} never ends");
}
