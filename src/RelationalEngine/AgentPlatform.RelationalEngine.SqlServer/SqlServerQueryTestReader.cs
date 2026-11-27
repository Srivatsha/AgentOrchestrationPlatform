// File: SqlServerQueryTestReader.cs
// Reads the result of a QUERY TEST run (project connections part b, SE-B04): unlike an approved query the result has no declaration, so the column schema comes from the reader itself.
//   * at most MaxColumns (50) columns are shown; the values of later columns are never read (a sequential reader skips them);
//   * a column whose type is not one of the readable types (binary, xml, sql_variant, rowversion, geography, CLR types, text ...) is listed with readable=false and NO value of it is read;
//   * a column the maker marked sensitive is never read either: its cell is the fixed text "[redacted]" (R24). Maker masking is a convenience, not a control (SE-B04);
//   * at most RowCap rows: the (cap + 1)th row only proves more existed, then SqlCommand.Cancel() runs BEFORE the reader is disposed (disposing drains every remaining row, R20);
//   * character cells are read in chunks with GetChars and cut at MaxCellCharacters (200): no cell is ever materialised beyond the cut;
//   * every cell becomes text (or null); a number or date is formatted with the invariant culture.
// Rows are read SYNCHRONOUSLY on purpose, as in SqlServerRowStreamer (a sync read streams a large value in packets; the deadline token is wired to SqlCommand.Cancel()). Database errors surface as
// SqlException for the provider to map to a code; no message is read here.

using System.Globalization;
using AgentPlatform.RelationalEngine.Application.Provider;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>Reads a query test result under the SE-B04 bounds.</summary>
internal static class SqlServerQueryTestReader
{
    /// <summary>Executes the command and reads its schema and at most RowCap rows.</summary>
    /// <param name="command">The command (already on the session's connection and transaction).</param>
    /// <param name="statement">The statement with the limits and the sensitive column names.</param>
    /// <param name="cancellationToken">The session's deadline token.</param>
    /// <returns>The columns, rows and flags. Database errors surface as SqlException.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Execute the reader (SequentialAccess, SingleResult) and describe up to MaxColumns columns from the reader's schema.
    /// 2. Read rows one at a time up to the cap plus one; per cell: unreadable type is null, sensitive is "[redacted]", SQL NULL is null, otherwise the text (character cells cut in chunks).
    /// 3. If reading stopped before the end of the result, Cancel() the command, then dispose the reader.
    /// </remarks>
    public static async Task<QueryTestReadResult> ReadAsync(SqlCommand command, QueryTestStatement statement, CancellationToken cancellationToken)
    {
        SqlDataReader? reader = null;
        var finished = false;
        try
        {
            reader = await command.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess | System.Data.CommandBehavior.SingleResult, cancellationToken).ConfigureAwait(false);
            using var cancelRegistration = cancellationToken.Register(static state => SqlServerRowStreamer.TryCancel((SqlCommand)state!), command);
            var shown = Math.Min(reader.FieldCount, statement.MaxColumns);
            var columns = new List<QueryTestColumn>(shown);
            var types = new string[shown];
            var sensitive = new bool[shown];
            for (var i = 0; i < shown; i++)
            {
                types[i] = SqlServerRowStreamer.NormalizeType(reader.GetDataTypeName(i));
                var name = reader.GetName(i);
                sensitive[i] = statement.SensitiveColumns.Contains(name);
                columns.Add(new QueryTestColumn(name, types[i], SqlServerRowStreamer.IsReadableType(types[i])));
            }

            var rows = new List<IReadOnlyList<string?>>();
            var truncated = false;
            var cellsTruncated = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!reader.Read())
                {
                    finished = true;
                    break;
                }

                if (rows.Count >= statement.RowCap)
                {
                    // The (cap + 1)th row only proves more existed; it is neither returned nor read.
                    truncated = true;
                    break;
                }

                var cells = new string?[shown];
                for (var i = 0; i < shown; i++)
                {
                    if (!columns[i].Readable)
                    {
                        cells[i] = null;
                    }
                    else if (sensitive[i])
                    {
                        cells[i] = SqlServerRowStreamer.RedactedText;
                    }
                    else if (reader.IsDBNull(i))
                    {
                        cells[i] = null;
                    }
                    else
                    {
                        var (text, cut) = ReadCell(reader, i, types[i], statement.MaxCellCharacters);
                        cells[i] = text;
                        cellsTruncated |= cut;
                    }
                }

                rows.Add(cells);
            }

            return new QueryTestReadResult(columns, reader.FieldCount > shown, rows, truncated, cellsTruncated, null);
        }
        finally
        {
            if (reader is not null)
            {
                if (!finished)
                {
                    SqlServerRowStreamer.TryCancel(command);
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

    /// <summary>Reads one non-null, readable cell as text.</summary>
    /// <param name="reader">The reader, positioned on the row (sequential: columns are read in order).</param>
    /// <param name="ordinal">The column ordinal.</param>
    /// <param name="type">The normalised type name (one of the readable types).</param>
    /// <param name="maxCharacters">The cell cap in characters.</param>
    /// <returns>The text and whether a character cell was cut.</returns>
    private static (string Text, bool Cut) ReadCell(SqlDataReader reader, int ordinal, string type, int maxCharacters)
    {
        var invariant = CultureInfo.InvariantCulture;
        switch (type)
        {
            case "char" or "varchar" or "nchar" or "nvarchar":
                return SqlServerRowStreamer.ReadText(reader, ordinal, maxCharacters);
            case "tinyint":
                return (reader.GetByte(ordinal).ToString(invariant), false);
            case "smallint":
                return (reader.GetInt16(ordinal).ToString(invariant), false);
            case "int":
                return (reader.GetInt32(ordinal).ToString(invariant), false);
            case "bigint":
                return (reader.GetInt64(ordinal).ToString(invariant), false);
            case "bit":
                return (reader.GetBoolean(ordinal) ? "true" : "false", false);
            case "decimal" or "money" or "smallmoney":
                return (reader.GetDecimal(ordinal).ToString(invariant), false);
            case "float":
                return (reader.GetDouble(ordinal).ToString("R", invariant), false);
            case "real":
                return (reader.GetFloat(ordinal).ToString("R", invariant), false);
            case "date":
                return (reader.GetDateTime(ordinal).ToString("yyyy-MM-dd", invariant), false);
            case "time":
                return (reader.GetFieldValue<TimeSpan>(ordinal).ToString("c", invariant), false);
            case "datetime" or "datetime2" or "smalldatetime":
                return (reader.GetDateTime(ordinal).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", invariant), false);
            case "datetimeoffset":
                return (reader.GetFieldValue<DateTimeOffset>(ordinal).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", invariant), false);
            case "uniqueidentifier":
                return (reader.GetGuid(ordinal).ToString("D"), false);
            default:
                // Unreachable: only readable types reach here.
                throw new InvalidOperationException("Unreadable column type.");
        }
    }
}
