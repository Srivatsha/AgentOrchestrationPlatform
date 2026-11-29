// File: QueueCsv.cs
// The pure CSV rendering of a work queue's items (build-queue-dispatch, owner decision of 2026-11-28, item 7). No I/O.
// Fixed columns, in order: reference, status, batch, source, addedByRun, createdAt, startedAt, endedAt, attempts, waitSeconds, handlingSeconds, neededPerson, category, reasonCode, errorMessage.
// Then, each group sorted by name and bounded to 60 columns (the first 60 names in sorted order; later names are left out):
//   in_<name>      InputMetadata.fields   the reporting fields written when the item was added
//   out_<name>     OutputData.fields      the reporting fields the performer's End step wrote
//   result_<name>  OutputData.result      the members of the declared result (nested values as JSON text)
// A name that is not letters, digits and underscore (at most 64) is never a column. Every cell is quoted (a quote inside is doubled) and a cell that starts with = + - @ tab or CR gets a leading
// single quote so a spreadsheet never evaluates it as a formula. Line ends are CRLF. Values only ever come from stored, already redacted columns; nothing is logged.

using System.Globalization;
using System.Text;
using System.Text.Json;

using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>One item as the export sees it.</summary>
/// <param name="Reference">The reference.</param>
/// <param name="Status">The status name.</param>
/// <param name="Batch">The batch id.</param>
/// <param name="Source">workflow, console or email.</param>
/// <param name="AddedByRun">The adding run.</param>
/// <param name="CreatedAt">When the item was added (UTC).</param>
/// <param name="StartedAt">When the latest claim began (UTC).</param>
/// <param name="EndedAt">When the item reached a final state (UTC).</param>
/// <param name="AttemptsSummary">AttemptsData.summary.</param>
/// <param name="Category">The last ended attempt's category.</param>
/// <param name="ReasonCode">The last ended attempt's reason code.</param>
/// <param name="ErrorMessage">The last ended attempt's plain message.</param>
/// <param name="InputFields">InputMetadata.fields.</param>
/// <param name="OutputFields">OutputData.fields.</param>
/// <param name="ResultMembers">OutputData.result members.</param>
public sealed record QueueExportItem(
    string? Reference,
    string Status,
    string? Batch,
    string? Source,
    Guid? AddedByRun,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    JsonElement? AttemptsSummary,
    string? Category,
    string? ReasonCode,
    string? ErrorMessage,
    IReadOnlyList<KeyValuePair<string, JsonElement>> InputFields,
    IReadOnlyList<KeyValuePair<string, JsonElement>> OutputFields,
    IReadOnlyList<KeyValuePair<string, JsonElement>> ResultMembers);

/// <summary>Collects the dynamic column names of an export while its rows stream by.</summary>
public sealed class QueueCsvColumns
{
    /// <summary>The most columns each dynamic group adds.</summary>
    public const int MaxPerGroup = 60;

    private const int MaxDistinctSeen = 2000;

    private readonly SortedSet<string> _in = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _out = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _result = new(StringComparer.Ordinal);

    /// <summary>Notes the dynamic names of one item.</summary>
    /// <param name="item">The item.</param>
    public void Observe(QueueExportItem item)
    {
        Add(_in, item.InputFields);
        Add(_out, item.OutputFields);
        Add(_result, item.ResultMembers);
    }

    /// <summary>Gets the dynamic column names, group by group, each group sorted and bounded.</summary>
    /// <returns>The input, output and result names.</returns>
    public (IReadOnlyList<string> In, IReadOnlyList<string> Out, IReadOnlyList<string> Result) Freeze() =>
        (_in.Take(MaxPerGroup).ToList(), _out.Take(MaxPerGroup).ToList(), _result.Take(MaxPerGroup).ToList());

    private static void Add(SortedSet<string> set, IReadOnlyList<KeyValuePair<string, JsonElement>> pairs)
    {
        foreach (var pair in pairs)
        {
            if (set.Count < MaxDistinctSeen && QueueFieldRules.IsValidName(pair.Key))
            {
                set.Add(pair.Key);
            }
        }
    }
}

/// <summary>Renders the CSV text.</summary>
public static class QueueCsv
{
    /// <summary>The fixed leading columns.</summary>
    public static readonly string[] FixedColumns =
    {
        "reference", "status", "batch", "source", "addedByRun", "createdAt", "startedAt", "endedAt", "attempts", "waitSeconds", "handlingSeconds", "neededPerson", "category", "reasonCode", "errorMessage",
    };

    /// <summary>Quotes one cell and neutralises a leading formula character.</summary>
    /// <param name="value">The raw value (null is an empty cell).</param>
    /// <returns>The quoted, safe cell.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A value whose first character is = + - @ tab or CR is prefixed with an apostrophe (the original rule).
    /// 2. A value whose first character after leading whitespace, quotes and control characters is = + - @ is prefixed too (spreadsheets skip those before reading a formula).
    /// 3. Quote the cell and double every quote inside it.
    /// </remarks>
    public static string Cell(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && (text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' || StartsWithFormulaAfterPadding(text)))
        {
            text = "'" + text;
        }

        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Reports whether the first character after leading whitespace, quotes and control characters is a formula starter.</summary>
    /// <param name="text">The raw text.</param>
    /// <returns>True when a spreadsheet would read it as a formula.</returns>
    private static bool StartsWithFormulaAfterPadding(string text)
    {
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\'')
            {
                continue;
            }

            return c is '=' or '+' or '-' or '@';
        }

        return false;
    }

    /// <summary>Renders the header line.</summary>
    /// <param name="columns">The frozen dynamic columns.</param>
    /// <returns>The header line with its CRLF.</returns>
    public static string Header((IReadOnlyList<string> In, IReadOnlyList<string> Out, IReadOnlyList<string> Result) columns) =>
        string.Join(",", FixedColumns.Concat(columns.In.Select(n => "in_" + n)).Concat(columns.Out.Select(n => "out_" + n)).Concat(columns.Result.Select(n => "result_" + n)).Select(Cell)) + "\r\n";

    /// <summary>Renders one item line.</summary>
    /// <param name="item">The item.</param>
    /// <param name="columns">The frozen dynamic columns.</param>
    /// <returns>The line with its CRLF.</returns>
    /// <remarks>Steps: write the fixed cells (times as UTC ISO, summary members as numbers or true/false), then each dynamic column by name (an item without it gets an empty cell).</remarks>
    public static string Row(QueueExportItem item, (IReadOnlyList<string> In, IReadOnlyList<string> Out, IReadOnlyList<string> Result) columns)
    {
        var cells = new List<string?>
        {
            item.Reference,
            item.Status,
            item.Batch,
            item.Source,
            item.AddedByRun?.ToString(),
            Iso(item.CreatedAt),
            item.StartedAt is { } s ? Iso(s) : null,
            item.EndedAt is { } e ? Iso(e) : null,
            Summary(item.AttemptsSummary, "attempts"),
            Summary(item.AttemptsSummary, "waitSeconds"),
            Summary(item.AttemptsSummary, "handlingSeconds"),
            Summary(item.AttemptsSummary, "neededPerson"),
            item.Category,
            item.ReasonCode,
            item.ErrorMessage,
        };
        cells.AddRange(columns.In.Select(n => Value(item.InputFields, n)));
        cells.AddRange(columns.Out.Select(n => Value(item.OutputFields, n)));
        cells.AddRange(columns.Result.Select(n => Value(item.ResultMembers, n)));
        return string.Join(",", cells.Select(Cell)) + "\r\n";
    }

    private static string Iso(DateTime moment) => DateTime.SpecifyKind(moment, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string? Summary(JsonElement? summary, string name) =>
        summary is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty(name, out var v) ? Scalar(v) : null;

    private static string? Value(IReadOnlyList<KeyValuePair<string, JsonElement>> pairs, string name)
    {
        foreach (var pair in pairs)
        {
            if (string.Equals(pair.Key, name, StringComparison.Ordinal))
            {
                return Scalar(pair.Value);
            }
        }

        return null;
    }

    /// <summary>A JSON value as cell text: strings as they are, numbers and booleans as written, null as empty, objects and arrays as JSON text.</summary>
    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };
}
