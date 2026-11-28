// File: TableJsonShaper.cs
// Component: TabularFiles.Application (build-tabular-file-reading, slice T1).
// Purpose: shapes a TableReadResult into the output of the `file.read_table` node (brief D1):
//   { "rows": [ { "_row": 2, "<field>": value, ... } ], "rowCount": n, "columns": [ { field, header, type, index } ], "truncated": b,
//     "skipped": [ { row, code, message } ], "skippedCount": n,
//     "file": { format, sizeBytes, sheet, sheets: [ { name, hidden } ], delimiter, encoding, dateSystem }, "untrusted": true }
// Output budget (SE-T01, TF-C13): at most 256 KiB of serialised UTF-8 JSON, measured incrementally while writing through CountingBufferWriter (a flush after
// every row, and every string value is pre-checked by its length so one huge value never reaches the buffer); exceeding it is TABLE_TOO_LARGE. Numbers are
// finite (Domain guarantees it); lone surrogates are replaced so Utf8JsonWriter cannot throw; `untrusted: true` is always present (TF-C16).
// Rules: no artifact or file is written; pure and deterministic.
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Application;

/// <summary>Writes the node output JSON.</summary>
public static class TableJsonShaper
{
    private static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.Create(UnicodeRanges.All);

    /// <summary>
    /// Shapes the table.
    /// Steps: 1) write the rows (the `_row` number first, then each kept field), flushing and checking the budget after each row; 2) write rowCount and
    /// columns; 3) write truncated, skipped (at most 100) and skippedCount; 4) write the file facts and untrusted; 5) flush and return the text.
    /// </summary>
    /// <param name="result">A successful read result.</param>
    /// <param name="capBytes">The output cap (the platform maximum is 256 KiB; configuration may only lower it).</param>
    /// <param name="bytes">The UTF-8 size of the output.</param>
    /// <returns>The JSON text.</returns>
    public static string Shape(TableReadResult result, int capBytes, out int bytes)
    {
        int cap = TableReadLimits.ClampLower(capBytes, TableReadLimits.MaxOutputBytes);
        var sink = new CountingBufferWriter(cap);
        using (var w = new Utf8JsonWriter(sink, new JsonWriterOptions { Encoder = Encoder, Indented = false }))
        {
            w.WriteStartObject();
            w.WriteStartArray("rows");
            var cols = result.Columns;
            foreach (var row in result.Rows)
            {
                w.WriteStartObject();
                w.WriteNumber("_row", row.RowNumber);
                for (int i = 0; i < cols.Count; i++)
                {
                    w.WritePropertyName(cols[i].Field);
                    WriteValue(w, row.Values[i], cap);
                }
                w.WriteEndObject();
                w.Flush();
                Guard(w, 0, cap);
            }
            w.WriteEndArray();
            w.WriteNumber("rowCount", result.Rows.Count);

            w.WriteStartArray("columns");
            foreach (var c in cols)
            {
                w.WriteStartObject();
                WriteString(w, "field", c.Field, cap);
                WriteString(w, "header", c.Header, cap);
                w.WriteString("type", TypeName(c.Type));
                w.WriteNumber("index", c.Index);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteBoolean("truncated", result.Truncated);

            w.WriteStartArray("skipped");
            foreach (var s in result.Skipped)
            {
                w.WriteStartObject();
                w.WriteNumber("row", s.Row);
                w.WriteString("code", s.Code);
                WriteString(w, "message", s.Message, cap);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("skippedCount", result.SkippedCount);

            var f = result.File!;
            w.WriteStartObject("file");
            w.WriteString("format", f.Format);
            w.WriteNumber("sizeBytes", f.SizeBytes);
            if (f.Sheet is not null) WriteString(w, "sheet", f.Sheet, cap);
            if (f.Format == "xlsx")
            {
                w.WriteStartArray("sheets");
                foreach (var sh in f.Sheets)
                {
                    w.WriteStartObject();
                    WriteString(w, "name", sh.Name, cap);
                    w.WriteBoolean("hidden", sh.Hidden);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (f.Delimiter is not null) w.WriteString("delimiter", f.Delimiter);
            if (f.Encoding is not null) w.WriteString("encoding", f.Encoding);
            if (f.DateSystem is not null) w.WriteString("dateSystem", f.DateSystem);
            w.WriteEndObject();
            w.WriteBoolean("untrusted", true);
            w.WriteEndObject();
            w.Flush();
            Guard(w, 0, cap);
        }
        bytes = sink.Written;
        return sink.ToText();
    }

    /// <summary>Writes one typed value: null, string, finite number, whole number, boolean, or ISO date text.</summary>
    private static void WriteValue(Utf8JsonWriter w, TableValue v, int cap)
    {
        switch (v.Kind)
        {
            case TableValueKind.Null: w.WriteNullValue(); break;
            case TableValueKind.Number: w.WriteNumberValue(v.Number); break;
            case TableValueKind.Integer: w.WriteNumberValue((long)v.Number); break;
            case TableValueKind.Boolean: w.WriteBooleanValue(v.Number != 0); break;
            default:
                string text = TableTextSanitizer.ReplaceLoneSurrogates(v.Text ?? string.Empty);
                Guard(w, text.Length, cap);
                w.WriteStringValue(text);
                break;
        }
    }

    /// <summary>Writes a string property after pre-checking its length against the budget.</summary>
    private static void WriteString(Utf8JsonWriter w, string name, string value, int cap)
    {
        string text = TableTextSanitizer.ReplaceLoneSurrogates(value);
        Guard(w, text.Length, cap);
        w.WriteString(name, text);
    }

    /// <summary>
    /// Aborts with TABLE_TOO_LARGE when the committed and pending bytes plus a lower bound for the next value (its character count; UTF-8 is never
    /// shorter than the characters) exceed the cap.
    /// </summary>
    private static void Guard(Utf8JsonWriter w, int extra, int cap)
    {
        if (w.BytesCommitted + w.BytesPending + (long)extra > cap) throw TableReadCodes.Fail(TableReadCodes.TableTooLarge);
    }

    /// <summary>The lower-case type name used in `columns[].type`.</summary>
    private static string TypeName(TableColumnType t) => t switch
    {
        TableColumnType.Number => "number", TableColumnType.Integer => "integer", TableColumnType.Boolean => "boolean",
        TableColumnType.Date => "date", TableColumnType.Datetime => "datetime", TableColumnType.Mixed => "mixed", _ => "text"
    };
}
