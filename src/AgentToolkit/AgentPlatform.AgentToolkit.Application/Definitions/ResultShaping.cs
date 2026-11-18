// File: ResultShaping.cs
// Engine-neutral result shaping (build-connector-framework D7; controls C34, C36). Every engine (today only HTTP) hands this code the parsed
// JSON; it never sees HTTP. Steps, in order:
//   1. Records come from the operation's recordsPath (RFC 6901 JSON Pointer; a target that is not an array is ONE record). The extractor stops
//      at the limit it is given, so no more than effectiveCap + 1 records are ever materialised (C34).
//   2. effectiveCap = min(1000, connection revision cap, tool cap if set, operation limit if set). Enumeration stops at cap + 1; the extra record
//      only sets truncated = true and is discarded, so truncated is true exactly when more records existed.
//   3. A shaped result of at most 50 records AND at most 64 KiB serialized (UTF-8) is returned inline. Anything bigger becomes an artifact plus a
//      summary {columns, rowCount, truncated, sample, artifactId}: the model never receives the full result (C36). The summary's column list is capped at
//      8 KiB (whole columns from the front, S14) so the summary stays inside its bound; the artifact document keeps every column. When the artifact cannot be
//      written the summary carries artifactId null and artifactUnavailable with a code, and still never the full result.
// The artifact document is one canonical JSON object {"columns":[...],"records":[...],"truncated":bool}; no CSV in this release.

using System.Text;
using System.Text.Json;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>The thresholds and caps of result shaping.</summary>
public static class ResultLimits
{
    /// <summary>The platform hard cap on records per call.</summary>
    public const int HardCap = 1000;

    /// <summary>Records returned inline at most, and records in a sample at most.</summary>
    public const int InlineRecords = 50;

    /// <summary>Serialized bytes returned inline at most, and bytes of a sample at most (64 KiB).</summary>
    public const int InlineBytes = 64 * 1024;

    /// <summary>Columns in a summary at most.</summary>
    public const int MaxColumns = 200;

    /// <summary>Serialized bytes of the column list in the model-facing summary at most (8 KiB, S14); the artifact document keeps every column.</summary>
    public const int MaxSummaryColumnBytes = 8 * 1024;

    /// <summary>Characters in a column name at most.</summary>
    public const int MaxColumnNameLength = 128;

    /// <summary>Records the column types are read from.</summary>
    public const int TypeSampleRecords = 1000;

    /// <summary>Computes the effective cap of a call.</summary>
    /// <param name="revisionCap">The connection revision's MaxRecordsPerCall (1 to 1,000).</param>
    /// <param name="toolCap">The tool version's cap, or null.</param>
    /// <param name="operationLimit">The operation's limit from the manifest, or null.</param>
    /// <returns>The smallest of 1,000 and every cap that is set.</returns>
    public static int EffectiveCap(int revisionCap, int? toolCap, int? operationLimit)
    {
        var cap = Math.Min(HardCap, Math.Max(1, revisionCap));
        if (toolCap is { } t)
        {
            cap = Math.Min(cap, Math.Max(1, t));
        }

        if (operationLimit is { } o)
        {
            cap = Math.Min(cap, Math.Max(1, o));
        }

        return cap;
    }
}

/// <summary>Pulls records out of a parsed response without materialising more than asked.</summary>
public static class RecordExtractor
{
    /// <summary>Resolves an RFC 6901 pointer.</summary>
    /// <param name="root">The document root.</param>
    /// <param name="pointer">The pointer; empty means the whole document.</param>
    /// <param name="found">The element found.</param>
    /// <returns>True when the pointer resolves.</returns>
    public static bool TryResolve(JsonElement root, string pointer, out JsonElement found)
    {
        found = root;
        if (string.IsNullOrEmpty(pointer))
        {
            return true;
        }

        if (pointer[0] != '/')
        {
            return false;
        }

        foreach (var raw in pointer[1..].Split('/'))
        {
            var token = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (found.ValueKind == JsonValueKind.Object && found.TryGetProperty(token, out var child))
            {
                found = child;
            }
            else if (found.ValueKind == JsonValueKind.Array && int.TryParse(token, out var index) && index >= 0 && index < found.GetArrayLength())
            {
                found = found[index];
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Appends records from one response body to a sink, stopping at the limit.</summary>
    /// <param name="root">The parsed body.</param>
    /// <param name="recordsPath">The operation's records pointer.</param>
    /// <param name="room">How many more records the sink may take (at least 0).</param>
    /// <param name="sink">Receives clones of the records.</param>
    /// <param name="pageRecords">Records this call added to the sink.</param>
    /// <returns>False when the pointer does not resolve; true otherwise.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the pointer; a missing target is a failure the caller reports as RESPONSE_NOT_JSON.
    /// 2. An array contributes its elements one by one and enumeration stops as soon as the sink is full; any other value is one record.
    /// </remarks>
    public static bool TryExtract(JsonElement root, string recordsPath, int room, List<JsonElement> sink, out int pageRecords)
    {
        pageRecords = 0;
        if (!TryResolve(root, recordsPath, out var target))
        {
            return false;
        }

        if (target.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in target.EnumerateArray())
            {
                if (pageRecords >= room)
                {
                    break;
                }

                sink.Add(element.Clone());
                pageRecords++;
            }
        }
        else if (room > 0)
        {
            sink.Add(target.Clone());
            pageRecords = 1;
        }

        return true;
    }
}

/// <summary>One column of a summary.</summary>
/// <param name="Name">The column name (cut to 128 characters).</param>
/// <param name="Type">string, number, boolean, object, array, null or mixed.</param>
public sealed record ResultColumn(string Name, string Type);

/// <summary>The shaped result of one call, before the artifact (if any) is written.</summary>
public sealed class ShapedResult
{
    private readonly byte[]? _artifactDocument;
    private readonly string? _inlineJson;
    private readonly string _summaryPrefix;

    internal ShapedResult(bool isInline, string? inlineJson, byte[]? artifactDocument, string summaryPrefix, int rowCount, bool truncated)
    {
        IsInline = isInline;
        _inlineJson = inlineJson;
        _artifactDocument = artifactDocument;
        _summaryPrefix = summaryPrefix;
        RowCount = rowCount;
        Truncated = truncated;
    }

    /// <summary>True when the whole result fits inline (at most 50 records and 64 KiB).</summary>
    public bool IsInline { get; }

    /// <summary>Records kept after the cap.</summary>
    public int RowCount { get; }

    /// <summary>True exactly when more records existed than the cap allowed.</summary>
    public bool Truncated { get; }

    /// <summary>The canonical artifact document; throws for an inline result.</summary>
    public byte[] ArtifactDocument => _artifactDocument ?? throw new InvalidOperationException("An inline result has no artifact document.");

    /// <summary>Builds the JSON the tool returns.</summary>
    /// <param name="artifactId">The committed artifact, or null.</param>
    /// <param name="artifactUnavailable">The code when the artifact could not be written, or null.</param>
    /// <returns>The inline result, or the summary with the artifact reference. Never the full result of a large call.</returns>
    public string ToToolJson(Guid? artifactId, string? artifactUnavailable)
    {
        if (IsInline)
        {
            return _inlineJson!;
        }

        var tail = artifactId is { } id
            ? "\"artifactId\":\"" + id.ToString("D") + "\"}"
            : "\"artifactId\":null,\"artifactUnavailable\":" + JsonSerializer.Serialize(artifactUnavailable ?? "ARTIFACT_WRITE_FAILED") + "}";
        return _summaryPrefix + tail;
    }
}

/// <summary>Turns collected records into the inline result or the summary plus artifact document.</summary>
public static class ResultShaper
{
    /// <summary>Shapes one call's records.</summary>
    /// <param name="collected">The records, at most cap + 1 of them.</param>
    /// <param name="cap">The effective cap.</param>
    /// <param name="moreAvailable">True when the engine stopped paging while the upstream still declared more records.</param>
    /// <returns>The shaped result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. truncated is true when more than cap records were collected; the extra one is dropped.
    /// 2. Serialize the kept records; at most 50 records and at most 64 KiB means an inline result {rowCount, truncated, records}.
    /// 3. Otherwise derive the columns (at most 200, names cut to 128, types from the first 1,000 records), the sample (at most 50 records and
    ///    64 KiB) and the canonical artifact document; the summary text is everything except the artifact id.
    /// </remarks>
    public static ShapedResult Shape(IReadOnlyList<JsonElement> collected, int cap, bool moreAvailable = false)
    {
        var truncated = collected.Count > cap || moreAvailable;
        var kept = truncated ? collected.Take(cap).ToList() : collected.ToList();
        var texts = kept.Select(e => e.GetRawText()).ToList();
        var totalBytes = texts.Sum(t => Encoding.UTF8.GetByteCount(t)) + Math.Max(0, texts.Count - 1);

        if (kept.Count <= ResultLimits.InlineRecords && totalBytes <= ResultLimits.InlineBytes)
        {
            var inline = "{\"rowCount\":" + kept.Count + ",\"truncated\":" + (truncated ? "true" : "false") + ",\"records\":[" + string.Join(',', texts) + "]}";
            return new ShapedResult(true, inline, null, string.Empty, kept.Count, truncated);
        }

        var columns = DeriveColumns(kept);
        var columnsJson = JsonSerializer.Serialize(columns.Select(c => new { name = c.Name, type = c.Type }));
        var summaryColumnsJson = BoundColumns(columns, columnsJson);
        var sample = new List<string>();
        var sampleBytes = 0;
        foreach (var text in texts.Take(ResultLimits.InlineRecords))
        {
            var size = Encoding.UTF8.GetByteCount(text) + 1;
            if (sampleBytes + size > ResultLimits.InlineBytes)
            {
                break;
            }

            sample.Add(text);
            sampleBytes += size;
        }

        var prefix = "{\"columns\":" + summaryColumnsJson + ",\"rowCount\":" + kept.Count + ",\"truncated\":" + (truncated ? "true" : "false")
            + ",\"sample\":[" + string.Join(',', sample) + "],";
        var document = Encoding.UTF8.GetBytes("{\"columns\":" + columnsJson + ",\"records\":[" + string.Join(',', texts) + "],\"truncated\":" + (truncated ? "true" : "false") + "}");
        return new ShapedResult(false, null, document, prefix, kept.Count, truncated);
    }

    /// <summary>Keeps the summary's column list within <see cref="ResultLimits.MaxSummaryColumnBytes"/>: whole columns from the front, none cut in half (S14).</summary>
    /// <param name="columns">Every derived column.</param>
    /// <param name="fullJson">The serialized full list.</param>
    /// <returns>The full list when it fits, otherwise the longest leading prefix of columns that fits.</returns>
    private static string BoundColumns(List<ResultColumn> columns, string fullJson)
    {
        if (Encoding.UTF8.GetByteCount(fullJson) <= ResultLimits.MaxSummaryColumnBytes)
        {
            return fullJson;
        }

        var kept = new List<ResultColumn>();
        var size = 2;
        foreach (var column in columns)
        {
            var piece = JsonSerializer.Serialize(new { name = column.Name, type = column.Type });
            var next = size + Encoding.UTF8.GetByteCount(piece) + 1;
            if (next > ResultLimits.MaxSummaryColumnBytes)
            {
                break;
            }

            kept.Add(column);
            size = next;
        }

        return JsonSerializer.Serialize(kept.Select(c => new { name = c.Name, type = c.Type }));
    }

    /// <summary>Derives the column list from the first 1,000 records.</summary>
    /// <param name="records">The kept records.</param>
    /// <returns>Up to 200 columns with names cut to 128 characters; one "value" column for records that are not objects.</returns>
    private static List<ResultColumn> DeriveColumns(IReadOnlyList<JsonElement> records)
    {
        var order = new List<string>();
        var types = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var record in records.Take(ResultLimits.TypeSampleRecords))
        {
            if (record.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in record.EnumerateObject())
                {
                    Note(order, types, Cut(property.Name), TypeName(property.Value));
                }
            }
            else
            {
                Note(order, types, "value", TypeName(record));
            }
        }

        return order.Take(ResultLimits.MaxColumns).Select(name =>
        {
            var seen = types[name];
            var concrete = seen.Where(t => t != "null").ToList();
            return new ResultColumn(name, concrete.Count == 0 ? "null" : concrete.Count == 1 ? concrete[0] : "mixed");
        }).ToList();
    }

    private static void Note(List<string> order, Dictionary<string, HashSet<string>> types, string name, string type)
    {
        if (!types.TryGetValue(name, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            types[name] = set;
            order.Add(name);
        }

        set.Add(type);
    }

    private static string Cut(string name) => name.Length <= ResultLimits.MaxColumnNameLength ? name : name[..ResultLimits.MaxColumnNameLength];

    private static string TypeName(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        _ => "null",
    };
}
