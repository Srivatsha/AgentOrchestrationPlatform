// File: PdfWorkerProtocol.cs
// The wire contract between the Runner (OutOfProcessPdfTextExtractor) and the PDF worker process (PdfWorkerHost). It is deliberately tiny and strict:
//   REQUEST: the PDF bytes on the worker's STANDARD INPUT (never a file, nothing at a predictable path), until end of input; the limits as ONE command-line
//            argument "--limits=a,b,c,..." of eleven non-negative integers (see ToArgument). The worker clamps every number to the platform maximum.
//   REPLY:   ONE JSON document on STANDARD OUTPUT, at most MaxReplyBytes, then exit code 0. Anything else (another exit code, a crash, no reply, a reply that is
//            too big, not JSON, or JSON that fails the checks below) is a failure and becomes PARSE_FAILED in the Runner. The worker's standard error is
//            read and thrown away; it is never logged or returned.
//   REPLY SHAPE: {"v":1,"errorCode":null|"CODE","pageCount":n,"truncated":b,"metadata":{"title":s|null,"author":..,"created":..,"producer":..},
//            "pages":[{"page":1,"text":"..","charCount":n,"textCut":b,"tables":[[["cell",..],..],..]}]}
// The Runner does NOT trust the reply. TryDeserialize accepts a reply only when every field is present with the right type, no unknown field exists, an error
// code is one of the codes a parse can legitimately produce, a successful reply has at least one page, page numbers run 1..n, every cap (pages, characters per
// page and in total, tables, rows, cells, cell text, metadata) holds, and no table appears when none was asked for. All text is passed through TextSanitizer
// again. A worker that claims success with no pages therefore cannot produce a result. This file holds no library type.

using System.Text.Encodings.Web;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Documents;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Request and reply encoding of the PDF worker process.</summary>
public static class PdfWorkerProtocol
{
    /// <summary>The largest reply the Runner accepts (24 MiB: caps on text and tables keep a legitimate reply far below this).</summary>
    public const int MaxReplyBytes = 24 * 1024 * 1024;

    /// <summary>The name of the limits argument.</summary>
    public const string LimitsArgumentPrefix = "--limits=";

    private static readonly HashSet<string> WorkerCodes = new(StringComparer.Ordinal)
    {
        DocumentReadingCodes.NotAPdf, DocumentReadingCodes.InvalidPdf, DocumentReadingCodes.PdfEncrypted,
        DocumentReadingCodes.DocumentTooLarge, DocumentReadingCodes.ParseTimeout
    };

    /// <summary>Encodes the limits as the one command-line argument.</summary>
    /// <param name="limits">The limits.</param>
    /// <returns>The argument text.</returns>
    public static string ToArgument(PdfExtractionLimits limits) => LimitsArgumentPrefix + string.Join(
        ',',
        limits.MaxInputBytes, limits.MaxPages, limits.MaxCharsPerPage, limits.MaxTotalChars,
        (long)limits.TotalTimeout.TotalMilliseconds, (long)limits.PageTimeout.TotalMilliseconds, limits.IncludeTables ? 1 : 0,
        limits.MaxTablesPerPage, limits.MaxRowsPerTable, limits.MaxCellsPerRow, limits.MaxCellChars);

    /// <summary>Reads the limits argument, clamping every value to the platform maximum.</summary>
    /// <param name="args">The worker's command-line arguments.</param>
    /// <param name="limits">The limits when the arguments are valid.</param>
    /// <returns>True when exactly one well-formed limits argument was given.</returns>
    public static bool TryParseArguments(string[] args, out PdfExtractionLimits limits)
    {
        limits = null!;
        if (args.Length != 1 || !args[0].StartsWith(LimitsArgumentPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = args[0][LimitsArgumentPrefix.Length..].Split(',');
        if (parts.Length != 11)
        {
            return false;
        }

        var values = new long[11];
        for (var i = 0; i < 11; i++)
        {
            if (!long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out values[i]))
            {
                return false;
            }
        }

        limits = new PdfExtractionLimits(
            Math.Clamp(values[0], 1, DocumentReadingLimits.MaxInputBytes),
            (int)Math.Clamp(values[1], 1, DocumentReadingLimits.MaxPages),
            (int)Math.Clamp(values[2], 1, DocumentReadingLimits.MaxCharsPerPage),
            (int)Math.Clamp(values[3], 1, DocumentReadingLimits.MaxTotalChars),
            TimeSpan.FromMilliseconds(Math.Clamp(values[4], 1, DocumentReadingLimits.MaxTotalSeconds * 1000L)),
            TimeSpan.FromMilliseconds(Math.Clamp(values[5], 1, DocumentReadingLimits.MaxPageSeconds * 1000L)),
            values[6] != 0,
            (int)Math.Clamp(values[7], 1, DocumentReadingLimits.MaxTablesPerPage),
            (int)Math.Clamp(values[8], 1, DocumentReadingLimits.MaxRowsPerTable),
            (int)Math.Clamp(values[9], 1, DocumentReadingLimits.MaxCellsPerRow),
            (int)Math.Clamp(values[10], 1, DocumentReadingLimits.MaxCellChars));
        return true;
    }

    /// <summary>Writes a result as the reply JSON.</summary>
    /// <param name="result">The result (failure or success).</param>
    /// <returns>The UTF-8 bytes.</returns>
    public static byte[] Serialize(PdfExtractionResult result)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            if (result.ErrorCode is null)
            {
                writer.WriteNull("errorCode");
            }
            else
            {
                writer.WriteString("errorCode", result.ErrorCode);
            }

            writer.WriteNumber("pageCount", result.PageCount);
            writer.WriteBoolean("truncated", result.Truncated);
            writer.WriteStartObject("metadata");
            WriteNullable(writer, "title", result.Metadata.Title);
            WriteNullable(writer, "author", result.Metadata.Author);
            WriteNullable(writer, "created", result.Metadata.Created);
            WriteNullable(writer, "producer", result.Metadata.Producer);
            writer.WriteEndObject();
            writer.WriteStartArray("pages");
            foreach (var page in result.Pages)
            {
                writer.WriteStartObject();
                writer.WriteNumber("page", page.Page);
                writer.WriteString("text", TextSanitizer.CleanText(page.Text));
                writer.WriteNumber("charCount", page.CharCount);
                writer.WriteBoolean("textCut", page.TextCut);
                writer.WriteStartArray("tables");
                foreach (var table in page.Tables)
                {
                    writer.WriteStartArray();
                    foreach (var row in table.Rows)
                    {
                        writer.WriteStartArray();
                        foreach (var cell in row)
                        {
                            writer.WriteStringValue(TextSanitizer.CleanText(cell));
                        }

                        writer.WriteEndArray();
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads and validates a reply (see the file header for every check).</summary>
    /// <param name="json">The reply bytes.</param>
    /// <param name="limits">The limits the request carried (the caps the reply must respect).</param>
    /// <returns>The validated result, or null when the reply is malformed or breaks a cap.</returns>
    public static PdfExtractionResult? TryDeserialize(ReadOnlySpan<byte> json, PdfExtractionLimits limits)
    {
        try
        {
            return Read(json, limits);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static PdfExtractionResult? Read(ReadOnlySpan<byte> json, PdfExtractionLimits limits)
    {
        using var document = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? errorCode = null;
        var sawCode = false;
        int pageCount = -1;
        bool? truncated = null;
        var metadata = PdfMetadata.Empty;
        var sawMetadata = false;
        var pages = new List<PdfPageResult>();
        var sawPages = false;
        var sawVersion = false;
        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "v" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var version) && version == 1:
                    sawVersion = true;
                    break;
                case "errorCode" when property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.String:
                    errorCode = property.Value.GetString();
                    sawCode = true;
                    break;
                case "pageCount" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var count) && count >= 0:
                    pageCount = count;
                    break;
                case "truncated" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    truncated = property.Value.GetBoolean();
                    break;
                case "metadata" when property.Value.ValueKind == JsonValueKind.Object:
                    if (!ReadMetadata(property.Value, out metadata))
                    {
                        return null;
                    }

                    sawMetadata = true;
                    break;
                case "pages" when property.Value.ValueKind == JsonValueKind.Array:
                    if (!ReadPages(property.Value, limits, pages))
                    {
                        return null;
                    }

                    sawPages = true;
                    break;
                default:
                    return null;
            }
        }

        if (!sawVersion || !sawCode || pageCount < 0 || truncated is null || !sawMetadata || !sawPages)
        {
            return null;
        }

        if (errorCode is not null)
        {
            return WorkerCodes.Contains(errorCode) && pages.Count == 0 && pageCount == 0 ? PdfExtractionResult.Fail(errorCode) : null;
        }

        var totalChars = pages.Sum(p => (long)p.Text.Length);
        if (pageCount < 1 || pages.Count < 1 || pages.Count > Math.Min(pageCount, limits.MaxPages) || totalChars > limits.MaxTotalChars)
        {
            return null;
        }

        return new PdfExtractionResult(null, pageCount, pages, metadata, truncated.Value);
    }

    private static bool ReadMetadata(JsonElement element, out PdfMetadata metadata)
    {
        metadata = PdfMetadata.Empty;
        string?[] values = new string?[4];
        var seen = 0;
        foreach (var property in element.EnumerateObject())
        {
            var slot = property.Name switch { "title" => 0, "author" => 1, "created" => 2, "producer" => 3, _ => -1 };
            if (slot < 0 || property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
            {
                return false;
            }

            var text = property.Value.GetString();
            if (text is not null && text.Length > DocumentReadingLimits.MaxMetadataChars)
            {
                return false;
            }

            values[slot] = text is null ? null : TextSanitizer.CleanText(text);
            seen |= 1 << slot;
        }

        if (seen != 0b1111)
        {
            return false;
        }

        metadata = new PdfMetadata(values[0], values[1], values[2], values[3]);
        return true;
    }

    private static bool ReadPages(JsonElement element, PdfExtractionLimits limits, List<PdfPageResult> pages)
    {
        if (element.GetArrayLength() > limits.MaxPages)
        {
            return false;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            int? number = null;
            string? text = null;
            int? charCount = null;
            bool? cut = null;
            IReadOnlyList<PdfTable>? tables = null;
            foreach (var property in item.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "page" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var n):
                        number = n;
                        break;
                    case "text" when property.Value.ValueKind == JsonValueKind.String:
                        text = TextSanitizer.CleanText(property.Value.GetString());
                        break;
                    case "charCount" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var c) && c >= 0:
                        charCount = c;
                        break;
                    case "textCut" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        cut = property.Value.GetBoolean();
                        break;
                    case "tables" when property.Value.ValueKind == JsonValueKind.Array:
                        tables = ReadTables(property.Value, limits);
                        if (tables is null)
                        {
                            return false;
                        }

                        break;
                    default:
                        return false;
                }
            }

            if (number != pages.Count + 1 || text is null || text.Length > limits.MaxCharsPerPage || charCount is null || cut is null || tables is null
                || (text.Length > 0 && charCount == 0) || (!limits.IncludeTables && tables.Count > 0))
            {
                return false;
            }

            pages.Add(new PdfPageResult(number.Value, text, tables, charCount.Value, cut.Value));
        }

        return true;
    }

    private static IReadOnlyList<PdfTable>? ReadTables(JsonElement element, PdfExtractionLimits limits)
    {
        if (element.GetArrayLength() > limits.MaxTablesPerPage)
        {
            return null;
        }

        var tables = new List<PdfTable>();
        foreach (var table in element.EnumerateArray())
        {
            if (table.ValueKind != JsonValueKind.Array || table.GetArrayLength() > limits.MaxRowsPerTable)
            {
                return null;
            }

            var rows = new List<IReadOnlyList<string>>();
            foreach (var row in table.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() > limits.MaxCellsPerRow)
                {
                    return null;
                }

                var cells = new List<string>();
                foreach (var cell in row.EnumerateArray())
                {
                    if (cell.ValueKind != JsonValueKind.String)
                    {
                        return null;
                    }

                    var value = cell.GetString()!;
                    if (value.Length > limits.MaxCellChars)
                    {
                        return null;
                    }

                    cells.Add(TextSanitizer.CleanText(value));
                }

                rows.Add(cells);
            }

            tables.Add(new PdfTable(rows));
        }

        return tables;
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }
}
