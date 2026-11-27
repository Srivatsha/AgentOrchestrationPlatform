// File: RelationalQueryTest.cs
// The types of a QUERY TEST job (build-project-connections-b D4; security amendments SE-B04, SE-B05, SE-B07, SE-B09, SE-B11): a maker test-runs one approvedQuery SELECT from the execution zone and
// sees the column schema and at most ten rows. The Platform API only inserts the job row and its payload row (connectors.RelationalQueryTestPayloads); the Runner reads the payload, runs it and
// stores ResultJson on the payload row. This file holds the payload record the store hands the service, the outcome the service hands the worker, the fixed message per outcome code (SE-B05: never
// a driver message, never a value) and the ONE builder of ResultJson, so the Platform API slice and the Console read exactly the shape written here.
//
// ResultJson, version 1 (an object; every text is fixed text, a column name, or a cell cut at 200 characters):
//   { "version":1, "outcomeCode":"OK"|<code>, "message":null|<fixed text>, "elapsedMs":<int>,
//     "columns":[{"name":..,"sqlType":..,"readable":true|false}], "columnsTruncated":false,
//     "rows":[[<text|null>,...]], "rowCount":<int>, "truncated":false, "cellsTruncated":false,
//     "writeRights":{"checked":true|false,"warnings":["LOGIN_CAN_WRITE",...],"loginCanWrite":true|false} }
// A row is an array aligned to "columns": text, null for SQL NULL or an unreadable column, "[redacted]" for a column the maker marked sensitive. ResultJson never exceeds 256 K characters: trailing
// rows are dropped and "truncated" set instead of failing.

using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>The payload row of a query test job as the Runner takes it (SE-B07: nothing in it is trusted until checked).</summary>
/// <param name="JobId">The job.</param>
/// <param name="TenantId">The payload's tenant; must equal the claimed job's tenant.</param>
/// <param name="QueryText">The query text (at most 8,000 characters).</param>
/// <param name="QueryTextSha256">Lower-case hex SHA-256 of the text; must match.</param>
/// <param name="ParametersJson">The declarations: an array of parameter declarations, or an object { "parameters": [...], "columns": [{ "name", "sensitive" }] } naming result columns the maker marked sensitive.</param>
/// <param name="SampleValuesJson">The values the maker typed ({ "name": value }), or null; the claim has already set them to NULL in the database, this copy lives in memory only.</param>
public sealed record QueryTestPayload(Guid JobId, Guid TenantId, string QueryText, string QueryTextSha256, string ParametersJson, string? SampleValuesJson);

/// <summary>What the service hands the worker to store for a query test job.</summary>
/// <param name="OutcomeCode">OK or the stable code; the job is Completed for OK and Failed otherwise.</param>
/// <param name="ResultJson">The result document (see the file header), or null when nothing may be stored (a missing payload, or the required audit record could not be written).</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
public sealed record QueryTestOutcome(string OutcomeCode, string? ResultJson, long ElapsedMs)
{
    /// <summary>True when the test ran and returned a result.</summary>
    public bool IsOk => string.Equals(OutcomeCode, ProviderTestOutcome.Ok, StringComparison.Ordinal);
}

/// <summary>The write-right facts of a query test (SE-B11).</summary>
/// <param name="Checked">True when the probe ran and succeeded.</param>
/// <param name="Warnings">The fixed warning codes of WriteRightWarnings.</param>
public sealed record QueryTestWriteRights(bool Checked, IReadOnlyList<string> Warnings)
{
    /// <summary>Not probed (the probe did not run or failed): "never checked".</summary>
    public static QueryTestWriteRights NotChecked { get; } = new(false, Array.Empty<string>());

    /// <summary>
    /// True when the login can change data or objects, or run procedures that might: any of LOGIN_CAN_WRITE, LOGIN_CAN_ALTER, LOGIN_CAN_EXECUTE, LOGIN_IS_SYSADMIN.
    /// Conservative on purpose (owner, 2026-11-27: read-only login); the raw warnings are stored too so a reader may decide otherwise. False when not checked: use <see cref="Checked"/> as well.
    /// </summary>
    public bool LoginCanWrite => Checked && Warnings.Any(w => w is WriteRightWarnings.LoginCanWrite or WriteRightWarnings.LoginCanAlter or WriteRightWarnings.LoginCanExecute or WriteRightWarnings.LoginIsSysadmin);
}

/// <summary>Fixed text per query test outcome code (SE-B05): never a driver message, an object name or a value.</summary>
public static class QueryTestMessages
{
    /// <summary>Gets the fixed text of an outcome code.</summary>
    /// <param name="code">The outcome code.</param>
    /// <returns>Null for OK; otherwise fixed text.</returns>
    public static string? For(string code) => code switch
    {
        ProviderTestOutcome.Ok => null,
        RelationalErrorCodes.DbObjectNotFound => "A table, view or column in the query does not exist, or this login cannot read it.",
        RelationalErrorCodes.DbConversionFailed => "A value could not be converted to the type the query needs.",
        RelationalErrorCodes.DbQueryTooExpensive => "The query is too expensive for a test run.",
        RelationalErrorCodes.DbPermissionDenied => "This connection's login does not have permission to run the query.",
        RelationalErrorCodes.DbTimeout => "The query did not finish in time.",
        RelationalErrorCodes.InvalidArguments => "A test value is missing or does not fit the type of its input.",
        RelationalErrorCodes.QueryNotReadOnly => "The query is not a single read-only statement within the allowed grammar.",
        RelationalErrorCodes.QueryTestPayloadInvalid => "The test run could not be checked, so nothing was run.",
        _ => RelationalErrorCodes.MessageFor(code),
    };
}

/// <summary>Builds ResultJson (SE-B04, SE-B11): the one writer of the document the API and Console read.</summary>
public static class QueryTestResultJson
{
    /// <summary>Builds the document, dropping trailing rows until it is at most 256 K characters.</summary>
    /// <param name="outcomeCode">OK or the stable code.</param>
    /// <param name="elapsedMs">Elapsed milliseconds.</param>
    /// <param name="read">The provider result, or null when nothing was read.</param>
    /// <param name="rights">The write-right facts.</param>
    /// <returns>The document text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Write the document with every row the provider returned.
    /// 2. While it is longer than the cap and rows remain, drop the last row, set truncated and write again (at most ten rows, so at most ten passes).
    /// </remarks>
    public static string Build(string outcomeCode, long elapsedMs, QueryTestReadResult? read, QueryTestWriteRights rights)
    {
        ArgumentNullException.ThrowIfNull(rights);
        var rows = read?.Rows ?? Array.Empty<IReadOnlyList<string?>>();
        var keep = rows.Count;
        var truncated = read?.Truncated ?? false;
        while (true)
        {
            var text = Write(outcomeCode, elapsedMs, read, rows.Take(keep).ToList(), truncated || keep < rows.Count, rights);
            if (text.Length <= QueryTestLimits.MaxResultJsonCharacters || keep == 0)
            {
                return text;
            }

            keep--;
        }
    }

    /// <summary>Writes one version of the document.</summary>
    private static string Write(string outcomeCode, long elapsedMs, QueryTestReadResult? read, IReadOnlyList<IReadOnlyList<string?>> rows, bool truncated, QueryTestWriteRights rights)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("outcomeCode", outcomeCode);
            var message = QueryTestMessages.For(outcomeCode);
            if (message is null)
            {
                writer.WriteNull("message");
            }
            else
            {
                writer.WriteString("message", message);
            }

            writer.WriteNumber("elapsedMs", elapsedMs);
            writer.WriteStartArray("columns");
            foreach (var column in read?.Columns ?? Array.Empty<QueryTestColumn>())
            {
                writer.WriteStartObject();
                writer.WriteString("name", column.Name);
                writer.WriteString("sqlType", column.SqlType);
                writer.WriteBoolean("readable", column.Readable);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("columnsTruncated", read?.ColumnsTruncated ?? false);
            writer.WriteStartArray("rows");
            foreach (var row in rows)
            {
                writer.WriteStartArray();
                foreach (var cell in row)
                {
                    if (cell is null)
                    {
                        writer.WriteNullValue();
                    }
                    else
                    {
                        writer.WriteStringValue(cell);
                    }
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
            writer.WriteNumber("rowCount", rows.Count);
            writer.WriteBoolean("truncated", truncated);
            writer.WriteBoolean("cellsTruncated", read?.CellsTruncated ?? false);
            writer.WriteStartObject("writeRights");
            writer.WriteBoolean("checked", rights.Checked);
            writer.WriteStartArray("warnings");
            foreach (var warning in rights.Warnings)
            {
                writer.WriteStringValue(warning);
            }

            writer.WriteEndArray();
            writer.WriteBoolean("loginCanWrite", rights.LoginCanWrite);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
