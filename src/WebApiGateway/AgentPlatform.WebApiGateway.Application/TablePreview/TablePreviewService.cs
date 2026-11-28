// File: TablePreviewService.cs
// Component: WebApiGateway.Application (build-tabular-file-reading, slice T3b; threat note control TF-C23, brief D9 and SE-T20).
// Purpose: the application service behind POST /api/v1/projects/{projectId}/table-preview. It owns everything that is not HTTP: the per-user and per-tenant
// rate limit, the ONE-preview-at-a-time gate (wait at most 5 s), the options object (JSON of the step's property names -> TableReadOptionsParser), the read
// through the same ITabularFileReader the Runner uses under a 15 s deadline, and the shaping of the response (first 20 rows, every string cut at 1,000
// characters). It stores nothing and holds no artifact port: the Platform API has no artifact writer (control C49).
// Response JSON (application/json):
//   { "columns": [ { field, header, type, index } ], "rows": [ { "_row": n, "<field>": value } ] (first 20), "rowCount": n, "truncated": b,
//     "skipped": [ { row, code, message } ], "skippedCount": n,
//     "file": { "format", "sheets": [ { name, hidden } ], "sheet", "delimiter", "encoding", "dateSystem" } (a field that does not apply is null; sheets is [] for CSV),
//     "error": null | { "code", "message", "row", "column" } }
// A file problem is a RESULT (error set, empty columns and rows), not an HTTP failure. Logs and audit facts hold ids, sizes, counts and codes only.
using System.Text;
using System.Text.Json;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.TablePreview;

/// <summary>The result of parsing the options part.</summary>
/// <param name="Options">The options, or null when invalid.</param>
/// <param name="Errors">The plain messages (empty when valid).</param>
public sealed record TablePreviewOptionsResult(TableReadOptions? Options, IReadOnlyList<string> Errors);

/// <summary>The outcome of one preview read.</summary>
/// <param name="Json">The response document.</param>
/// <param name="Facts">The audit facts of a successful read, or null when the file failed.</param>
/// <param name="ErrorCode">The file failure code, or null.</param>
public sealed record TablePreviewResult(string Json, TabularReadFacts? Facts, string? ErrorCode);

/// <summary>The preview's gate lease; disposing it frees the gate once.</summary>
public interface ITablePreviewLease : IDisposable
{
}

/// <summary>The preview operations the controller calls.</summary>
public interface ITablePreviewService
{
    /// <summary>Gets the upload time limit.</summary>
    TimeSpan UploadTimeout { get; }

    /// <summary>Counts one preview against the user's and the tenant's limits.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <returns>True when admitted.</returns>
    bool TryAdmit(Guid tenantId, Guid userId);

    /// <summary>Waits for the one-at-a-time gate.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>A lease, or null when the gate stayed busy for the whole wait.</returns>
    Task<ITablePreviewLease?> AcquireAsync(CancellationToken cancellationToken);

    /// <summary>Parses the options part.</summary>
    /// <param name="utf8Json">The options JSON text bytes (at most 16 KiB).</param>
    /// <returns>The options or the plain messages.</returns>
    TablePreviewOptionsResult ParseOptions(ReadOnlySpan<byte> utf8Json);

    /// <summary>Reads the file and shapes the response.</summary>
    /// <param name="file">The file bytes.</param>
    /// <param name="options">The parsed options.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The result.</returns>
    TablePreviewResult Read(ReadOnlyMemory<byte> file, TableReadOptions options, CancellationToken cancellationToken);
}

/// <summary>The preview service (a singleton: it holds the gate and the limiter).</summary>
public sealed class TablePreviewService : ITablePreviewService
{
    private static readonly HashSet<string> OptionNames = new(StringComparer.Ordinal)
    {
        "Format", "Sheet", "HeaderRow", "Delimiter", "Encoding", "ColumnTypes", "DecimalSeparator", "DateFormat", "Columns", "MaxRows", "IfMoreRows", "OnBadRow", "SkipEmptyRows",
    };

    private readonly ITabularFileReader _reader;
    private readonly TablePreviewRateLimiter _limiter;
    private readonly TablePreviewOptions _options;
    private readonly ILogger<TablePreviewService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the service.</summary>
    /// <param name="reader">The shared pure reader.</param>
    /// <param name="limiter">The per-user and per-tenant limiter.</param>
    /// <param name="options">The limits (lower-only).</param>
    /// <param name="logger">Logger (sizes and codes only).</param>
    public TablePreviewService(ITabularFileReader reader, TablePreviewRateLimiter limiter, TablePreviewOptions options, ILogger<TablePreviewService> logger)
    {
        _reader = reader;
        _limiter = limiter;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public TimeSpan UploadTimeout => _options.EffectiveUpload();

    /// <inheritdoc />
    public bool TryAdmit(Guid tenantId, Guid userId) => _limiter.TryHit(tenantId, userId);

    /// <inheritdoc />
    /// <remarks>Steps: wait on the semaphore for at most the gate wait; a timeout is null (the caller answers 429 PREVIEW_BUSY); otherwise return a lease that releases once.</remarks>
    public async Task<ITablePreviewLease?> AcquireAsync(CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(_options.EffectiveGateWait(), cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new Lease(_gate);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps: 1) the text must be one JSON object (depth at most 4, no comments, no trailing commas, no duplicate names); 2) every name must be one of the
    /// step's 13 property names (an unknown name is refused without echoing it); 3) every value is a string, a whole number, a boolean or null and becomes the
    /// step's text form; 4) TableReadOptionsParser turns the bag into options or plain messages.
    /// </remarks>
    public TablePreviewOptionsResult ParseOptions(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty)
        {
            return Parse(new Dictionary<string, string?>());
        }

        var bag = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 4, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            using var doc = JsonDocument.ParseValue(ref reader);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Invalid("The options must be a JSON object of the step's property names.");
            }

            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!OptionNames.Contains(property.Name))
                {
                    return Invalid("The options hold a property that is not one of the Read table step's properties.");
                }

                if (bag.ContainsKey(property.Name))
                {
                    return Invalid("The options name the same property twice.");
                }

                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        bag[property.Name] = property.Value.GetString();
                        break;
                    case JsonValueKind.Number when property.Value.TryGetInt64(out var whole):
                        bag[property.Name] = whole.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case JsonValueKind.True:
                        bag[property.Name] = "true";
                        break;
                    case JsonValueKind.False:
                        bag[property.Name] = "false";
                        break;
                    case JsonValueKind.Null:
                        bag[property.Name] = null;
                        break;
                    default:
                        return Invalid("Every option must be a text, a whole number, true or false.");
                }
            }
        }
        catch (JsonException)
        {
            return Invalid("The options are not valid JSON.");
        }
        catch (InvalidOperationException)
        {
            return Invalid("The options are not valid JSON.");
        }

        return Parse(bag);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps: 1) link the request token with the parse deadline; 2) call the shared reader (it never throws for file content); 3) a failure becomes an
    /// error result (a timeout says the preview's own deadline); 4) a success is re-written with the first 20 rows and every string cut at 1,000 characters;
    /// 5) log counts and the code only.
    /// </remarks>
    public TablePreviewResult Read(ReadOnlyMemory<byte> file, TableReadOptions options, CancellationToken cancellationToken)
    {
        var deadline = _options.EffectiveDeadline();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(deadline);
        var outcome = _reader.Read(file, null, options, cts.Token);
        if (!outcome.Succeeded)
        {
            var failure = outcome.Failure!;
            var message = failure.Code == TableReadCodes.TableReadTimeout
                ? $"Reading the file took longer than {(int)deadline.TotalSeconds} seconds."
                : failure.Message;
            _logger.LogInformation("Table preview: the file failed with {Code} ({SizeBytes} bytes).", failure.Code, file.Length);
            if (outcome.UnexpectedExceptionType is not null)
            {
                _logger.LogWarning("Table preview: an unexpected {ExceptionType} was mapped to {Code}.", outcome.UnexpectedExceptionType, failure.Code);
            }

            return new TablePreviewResult(ErrorJson(failure.Code, message, failure.Row, failure.Column), null, failure.Code);
        }

        var facts = outcome.Facts!;
        _logger.LogInformation("Table preview: read {Rows} rows and {Columns} columns from a {Format} file of {SizeBytes} bytes ({Skipped} skipped).", facts.RowCount, facts.ColumnCount, facts.Format, facts.SizeBytes, facts.SkippedCount);
        return new TablePreviewResult(ShapeResponse(outcome.OutputJson!), facts, null);
    }

    /// <summary>Runs the shared options parser over a bag and wraps the result.</summary>
    private static TablePreviewOptionsResult Parse(IReadOnlyDictionary<string, string?> bag)
    {
        var parsed = TableReadOptionsParser.Parse(bag);
        return parsed.IsValid ? new TablePreviewOptionsResult(parsed.Options, Array.Empty<string>()) : new TablePreviewOptionsResult(null, parsed.Errors);
    }

    /// <summary>One plain refusal of the options part.</summary>
    private static TablePreviewOptionsResult Invalid(string message) => new(null, new[] { message });

    /// <summary>
    /// Re-writes the reader's D1 output as the preview response.
    /// Steps: parse the output JSON (at most 256 KiB, produced by our own shaper); write columns, the first 20 rows, rowCount, truncated, skipped, skippedCount and
    /// the file facts, cutting every string at 1,000 characters; error is null.
    /// </summary>
    private static string ShapeResponse(string outputJson)
    {
        using var doc = JsonDocument.Parse(outputJson);
        var root = doc.RootElement;
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("columns");
            foreach (var column in root.GetProperty("columns").EnumerateArray())
            {
                w.WriteStartObject();
                WriteCut(w, "field", column.GetProperty("field"));
                WriteCut(w, "header", column.GetProperty("header"));
                w.WriteString("type", column.GetProperty("type").GetString());
                w.WriteNumber("index", column.GetProperty("index").GetInt32());
                w.WriteEndObject();
            }

            w.WriteEndArray();

            w.WriteStartArray("rows");
            var written = 0;
            foreach (var row in root.GetProperty("rows").EnumerateArray())
            {
                if (written++ >= TablePreviewOptions.ResponseRows)
                {
                    break;
                }

                w.WriteStartObject();
                foreach (var cell in row.EnumerateObject())
                {
                    w.WritePropertyName(Cut(cell.Name));
                    WriteCutValue(w, cell.Value);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteNumber("rowCount", root.GetProperty("rowCount").GetInt32());
            w.WriteBoolean("truncated", root.GetProperty("truncated").GetBoolean());

            w.WriteStartArray("skipped");
            foreach (var skipped in root.GetProperty("skipped").EnumerateArray())
            {
                w.WriteStartObject();
                w.WriteNumber("row", skipped.GetProperty("row").GetInt32());
                w.WriteString("code", skipped.GetProperty("code").GetString());
                WriteCut(w, "message", skipped.GetProperty("message"));
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteNumber("skippedCount", root.GetProperty("skippedCount").GetInt32());

            var file = root.GetProperty("file");
            w.WriteStartObject("file");
            WriteOptionalText(w, "format", file, "format");
            w.WriteStartArray("sheets");
            if (file.TryGetProperty("sheets", out var sheets))
            {
                foreach (var sheet in sheets.EnumerateArray())
                {
                    w.WriteStartObject();
                    WriteCut(w, "name", sheet.GetProperty("name"));
                    w.WriteBoolean("hidden", sheet.GetProperty("hidden").GetBoolean());
                    w.WriteEndObject();
                }
            }

            w.WriteEndArray();
            WriteOptionalText(w, "sheet", file, "sheet");
            WriteOptionalText(w, "delimiter", file, "delimiter");
            WriteOptionalText(w, "encoding", file, "encoding");
            WriteOptionalText(w, "dateSystem", file, "dateSystem");
            w.WriteEndObject();
            w.WriteNull("error");
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Builds the response of a file that could not be read: empty table, file facts null, the error set.</summary>
    private static string ErrorJson(string code, string message, int? row, int? column)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("columns");
            w.WriteEndArray();
            w.WriteStartArray("rows");
            w.WriteEndArray();
            w.WriteNumber("rowCount", 0);
            w.WriteBoolean("truncated", false);
            w.WriteStartArray("skipped");
            w.WriteEndArray();
            w.WriteNumber("skippedCount", 0);
            w.WriteStartObject("file");
            w.WriteNull("format");
            w.WriteStartArray("sheets");
            w.WriteEndArray();
            w.WriteNull("sheet");
            w.WriteNull("delimiter");
            w.WriteNull("encoding");
            w.WriteNull("dateSystem");
            w.WriteEndObject();
            w.WriteStartObject("error");
            w.WriteString("code", code);
            w.WriteString("message", Cut(message));
            if (row is { } r)
            {
                w.WriteNumber("row", r);
            }
            else
            {
                w.WriteNull("row");
            }

            if (column is { } c)
            {
                w.WriteNumber("column", c);
            }
            else
            {
                w.WriteNull("column");
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Writes a string property cut at 1,000 characters (a non-string is written as it is).</summary>
    private static void WriteCut(Utf8JsonWriter w, string name, JsonElement value)
    {
        w.WritePropertyName(name);
        WriteCutValue(w, value);
    }

    /// <summary>Writes a JSON value of a cell: strings are cut, other scalars are copied.</summary>
    private static void WriteCutValue(Utf8JsonWriter w, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            w.WriteStringValue(Cut(value.GetString() ?? string.Empty));
        }
        else
        {
            value.WriteTo(w);
        }
    }

    /// <summary>Writes a file fact under a name, or null when the source has no such property.</summary>
    private static void WriteOptionalText(Utf8JsonWriter w, string name, JsonElement file, string sourceName)
    {
        if (file.TryGetProperty(sourceName, out var value) && value.ValueKind == JsonValueKind.String)
        {
            w.WriteString(name, Cut(value.GetString() ?? string.Empty));
        }
        else
        {
            w.WriteNull(name);
        }
    }

    /// <summary>Cuts a string at 1,000 characters without splitting a surrogate pair.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, at most 1,000 characters.</returns>
    internal static string Cut(string text)
    {
        if (text.Length <= TablePreviewOptions.ResponseValueChars)
        {
            return text;
        }

        var end = TablePreviewOptions.ResponseValueChars;
        if (char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }

        return text[..end];
    }

    /// <summary>Releases the gate exactly once.</summary>
    private sealed class Lease : ITablePreviewLease
    {
        private SemaphoreSlim? _gate;

        /// <summary>Creates the lease over a gate that is already held.</summary>
        /// <param name="gate">The gate.</param>
        public Lease(SemaphoreSlim gate) => _gate = gate;

        /// <summary>Frees the gate (a second call does nothing).</summary>
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
