// File: SqlServerRowStreamer.cs
// Streams a result under the engine's limits (threat model R15, R16, R19, R20, R21, R24). The reader is opened with SequentialAccess and SingleResult and
// BEFORE the first row is read the engine compares the reader's columns with the declaration:
//   * every column type must be one of the readable types (tinyint ... uniqueidentifier); anything else (binary, xml, sql_variant, rowversion, geography,
//     geometry, hierarchyid, CLR types, text) is UNSUPPORTED_COLUMN_TYPE;
//   * the column COUNT, names (ordinal) and types must equal the declaration, otherwise RESULT_SHAPE_CHANGED and nothing is returned (a sensitive column,
//     which the engine redacts, is compared by name only).
// Rows are then read one at a time, never more than the effective cap plus one: the extra row is only read to prove more existed (Truncated). A running byte
// count of the UTF-8 size of every cell stops the read at the byte cap (TruncatedBy "bytes"). Character cells are read in chunks with GetChars and cut at
// the cell cap (a marker is returned), so no cell is ever materialised beyond it. A sensitive column is NOT read at all: its value in the output is the
// fixed text "[redacted]" (R24). When the read stops early, SqlCommand.Cancel() runs BEFORE the reader is disposed (disposing a reader drains every
// remaining row) so the server stops the work (R20). Rows become JSON objects keyed by the declared column names.

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>Reads rows from an executed command under the limits.</summary>
internal static class SqlServerRowStreamer
{
    /// <summary>The text that replaces every value of a sensitive column (R24).</summary>
    public const string RedactedText = "[redacted]";

    /// <summary>Executes the command and streams its rows.</summary>
    /// <param name="command">The command (already on the session's connection and transaction).</param>
    /// <param name="columns">The declared result columns.</param>
    /// <param name="limits">The call limits.</param>
    /// <param name="cancellationToken">The session's deadline token.</param>
    /// <returns>The records and flags; or a failure code for shape or type problems. Database errors surface as SqlException for the caller to map.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Execute the reader (SequentialAccess, SingleResult); check types, then count, names and types against the declaration; on a mismatch cancel and fail.
    /// 2. Read rows until the cap plus one or the byte cap; build each row as JSON, redacting sensitive columns without reading them.
    /// 3. If reading stopped before the end of the result, Cancel() the command, then dispose the reader.
    /// </remarks>
    public static async Task<RelationalReadResult> ReadAsync(SqlCommand command, IReadOnlyList<RelationalColumnDeclaration> columns, RelationalExecutionLimits limits, CancellationToken cancellationToken)
    {
        SqlDataReader? reader = null;
        var finished = false;
        try
        {
            reader = await command.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess | System.Data.CommandBehavior.SingleResult, cancellationToken).ConfigureAwait(false);
            // Rows are read SYNCHRONOUSLY on purpose: ReadAsync buffers a whole large (max) value even under SequentialAccess (measured: a 5 MB cell allocated 10 MB), the
            // sync reader streams it in packets. A sync read cannot observe a token, so the token is wired to SqlCommand.Cancel(), which ends the server-side request and makes
            // a blocked read throw; the provider then maps that to DB_TIMEOUT (deadline) or rethrows cancellation (caller).
            using var cancelRegistration = cancellationToken.Register(static state => TryCancel((SqlCommand)state!), command);
            var shapeCode = CheckShape(reader, columns);
            if (shapeCode is not null)
            {
                return RelationalReadResult.Fail(shapeCode);
            }

            var types = Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetDataTypeName(i).ToLowerInvariant()).ToArray();
            var records = new List<JsonElement>();
            long bytes = 0;
            var cellsTruncated = false;
            var truncated = false;
            string? truncatedBy = null;
            var buffer = new ArrayBufferWriter<byte>(1024);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!reader.Read())
                {
                    finished = true;
                    break;
                }

                if (records.Count >= limits.EffectiveCap)
                {
                    // The (cap + 1)th row only proves more existed; it is neither returned nor read further.
                    truncated = true;
                    truncatedBy = "rows";
                    break;
                }

                buffer.Clear();
                long rowBytes;
                bool rowCellTruncated;
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    (rowBytes, rowCellTruncated) = WriteRow(reader, columns, types, writer, limits.MaxCellCharacters);
                }

                if (bytes + rowBytes > limits.MaxBytes)
                {
                    truncated = true;
                    truncatedBy = "bytes";
                    break;
                }

                bytes += rowBytes;
                cellsTruncated |= rowCellTruncated;
                using var document = JsonDocument.Parse(buffer.WrittenMemory);
                records.Add(document.RootElement.Clone());
            }

            return new RelationalReadResult(records, truncated, truncatedBy, bytes, cellsTruncated, null);
        }
        finally
        {
            if (reader is not null)
            {
                if (!finished)
                {
                    TryCancel(command);
                }

                try
                {
                    await reader.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // After a cancel or a timeout the reader can fail to drain; the session's rollback and close end the server-side work.
                }
            }
        }
    }

    /// <summary>Cancels the server-side command without throwing (R20).</summary>
    /// <param name="command">The command.</param>
    private static void TryCancel(SqlCommand command)
    {
        try
        {
            command.Cancel();
        }
        catch (Exception)
        {
            // Nothing more to do: the connection is closed by the session.
        }
    }

    /// <summary>Checks the reader's columns against the declaration before any row is read (R15, R16).</summary>
    /// <param name="reader">The open reader.</param>
    /// <param name="columns">The declared columns.</param>
    /// <returns>Null when the shape matches, else UNSUPPORTED_COLUMN_TYPE or RESULT_SHAPE_CHANGED.</returns>
    private static string? CheckShape(SqlDataReader reader, IReadOnlyList<RelationalColumnDeclaration> columns)
    {
        var actual = Enumerable.Range(0, reader.FieldCount).Select(i => (Name: reader.GetName(i), Type: NormalizeType(reader.GetDataTypeName(i)))).ToList();
        if (actual.Any(a => !IsReadableType(a.Type)))
        {
            return RelationalErrorCodes.UnsupportedColumnType;
        }

        if (actual.Count != columns.Count)
        {
            return RelationalErrorCodes.ResultShapeChanged;
        }

        for (var i = 0; i < actual.Count; i++)
        {
            if (!string.Equals(actual[i].Name, columns[i].Name, StringComparison.Ordinal))
            {
                return RelationalErrorCodes.ResultShapeChanged;
            }

            if (!columns[i].Sensitive && !SameType(actual[i].Type, columns[i].SqlType))
            {
                return RelationalErrorCodes.ResultShapeChanged;
            }
        }

        return null;
    }

    /// <summary>Normalises a driver type name to the SQL type name in lower case; CLR and unknown types keep a marker that is never readable.</summary>
    /// <param name="dataTypeName">The name from GetDataTypeName.</param>
    /// <returns>The normalised name.</returns>
    public static string NormalizeType(string dataTypeName)
    {
        var name = dataTypeName.ToLowerInvariant();
        return name == "numeric" ? "decimal" : name;
    }

    /// <summary>Gets whether a type is one of the readable types of R16.</summary>
    /// <param name="normalizedType">The normalised type name.</param>
    /// <returns>True when the engine reads it.</returns>
    public static bool IsReadableType(string normalizedType) =>
        normalizedType is "tinyint" or "smallint" or "int" or "bigint" or "bit" or "decimal" or "money" or "smallmoney" or "float" or "real"
            or "char" or "varchar" or "nchar" or "nvarchar" or "date" or "time" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "uniqueidentifier";

    /// <summary>Compares an actual and a declared type (numeric and decimal are the same SQL type).</summary>
    private static bool SameType(string actual, string declared) => string.Equals(actual, NormalizeType(declared), StringComparison.Ordinal);

    /// <summary>Writes one row as a JSON object and returns its UTF-8 cell byte count.</summary>
    private static (long Bytes, bool CellTruncated) WriteRow(
        SqlDataReader reader, IReadOnlyList<RelationalColumnDeclaration> columns, string[] types, Utf8JsonWriter writer, int maxCellCharacters)
    {
        long bytes = 0;
        var cellTruncated = false;
        writer.WriteStartObject();
        for (var i = 0; i < columns.Count; i++)
        {
            writer.WritePropertyName(columns[i].Name);
            if (columns[i].Sensitive)
            {
                // R24: the value is never read, so it cannot reach a result, a log, a record or an artifact.
                writer.WriteStringValue(RedactedText);
                bytes += RedactedText.Length;
                continue;
            }

            // Synchronous on purpose: IsDBNullAsync buffers a whole large value under SequentialAccess, IsDBNull reads only the column header.
            if (reader.IsDBNull(i))
            {
                writer.WriteNullValue();
                bytes += 4;
                continue;
            }

            switch (types[i])
            {
                case "char" or "varchar" or "nchar" or "nvarchar":
                {
                    var (text, cut) = ReadText(reader, i, maxCellCharacters);
                    cellTruncated |= cut;
                    writer.WriteStringValue(text);
                    bytes += Encoding.UTF8.GetByteCount(text);
                    break;
                }

                case "tinyint":
                    bytes += WriteNumber(writer, reader.GetByte(i).ToString(CultureInfo.InvariantCulture));
                    break;
                case "smallint":
                    bytes += WriteNumber(writer, reader.GetInt16(i).ToString(CultureInfo.InvariantCulture));
                    break;
                case "int":
                    bytes += WriteNumber(writer, reader.GetInt32(i).ToString(CultureInfo.InvariantCulture));
                    break;
                case "bigint":
                    bytes += WriteNumber(writer, reader.GetInt64(i).ToString(CultureInfo.InvariantCulture));
                    break;
                case "bit":
                {
                    var value = reader.GetBoolean(i);
                    writer.WriteBooleanValue(value);
                    bytes += value ? 4 : 5;
                    break;
                }

                case "decimal" or "money" or "smallmoney":
                    bytes += WriteNumber(writer, reader.GetDecimal(i).ToString(CultureInfo.InvariantCulture));
                    break;
                case "float":
                    bytes += WriteNumber(writer, reader.GetDouble(i).ToString("R", CultureInfo.InvariantCulture));
                    break;
                case "real":
                    bytes += WriteNumber(writer, reader.GetFloat(i).ToString("R", CultureInfo.InvariantCulture));
                    break;
                case "date":
                    bytes += WriteString(writer, reader.GetDateTime(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    break;
                case "time":
                    bytes += WriteString(writer, reader.GetFieldValue<TimeSpan>(i).ToString("c", CultureInfo.InvariantCulture));
                    break;
                case "datetime" or "datetime2" or "smalldatetime":
                    bytes += WriteString(writer, reader.GetDateTime(i).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                    break;
                case "datetimeoffset":
                    bytes += WriteString(writer, reader.GetFieldValue<DateTimeOffset>(i).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                    break;
                case "uniqueidentifier":
                    bytes += WriteString(writer, reader.GetGuid(i).ToString("D"));
                    break;
                default:
                    // Unreachable: CheckShape refused every other type before the first row.
                    throw new InvalidOperationException("Unreadable column type.");
            }
        }

        writer.WriteEndObject();
        writer.Flush();
        return (bytes, cellTruncated);
    }

    /// <summary>Writes a raw JSON number from its invariant text and returns its byte count.</summary>
    private static int WriteNumber(Utf8JsonWriter writer, string text)
    {
        writer.WriteRawValue(text);
        return text.Length;
    }

    /// <summary>Writes a string value and returns its UTF-8 byte count.</summary>
    private static int WriteString(Utf8JsonWriter writer, string text)
    {
        writer.WriteStringValue(text);
        return Encoding.UTF8.GetByteCount(text);
    }

    /// <summary>Reads a character cell in chunks and cuts it at the cell cap (R16).</summary>
    /// <param name="reader">The reader, positioned on the column (sequential access).</param>
    /// <param name="ordinal">The column ordinal.</param>
    /// <param name="maxCharacters">The cell cap in characters.</param>
    /// <returns>The text and whether it was cut.</returns>
    private static (string Text, bool Cut) ReadText(SqlDataReader reader, int ordinal, int maxCharacters)
    {
        var builder = new StringBuilder();
        var chunk = new char[Math.Min(4096, Math.Max(1, maxCharacters))];
        long offset = 0;
        while (builder.Length < maxCharacters)
        {
            var want = (int)Math.Min(chunk.Length, maxCharacters - builder.Length);
            var read = reader.GetChars(ordinal, offset, chunk, 0, want);
            if (read <= 0)
            {
                return (builder.ToString(), false);
            }

            builder.Append(chunk, 0, (int)read);
            offset += read;
        }

        // The cap is reached: one more character proves the cell is longer (and is not kept).
        var probe = new char[1];
        var more = reader.GetChars(ordinal, offset, probe, 0, 1) > 0;
        if (more && builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
        {
            builder.Length--;
        }

        return (builder.ToString(), more);
    }
}
