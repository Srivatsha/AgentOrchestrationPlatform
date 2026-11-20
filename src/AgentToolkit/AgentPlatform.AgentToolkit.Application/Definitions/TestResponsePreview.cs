// File: TestResponsePreview.cs
// The bounded, scrubbed preview a credentialed test shows the user instead of the response (connection-wizard.md section 5.3 step 6, control W13). The preview is the SHAPE
// of the response, never its content:
//   * only a body whose Content-Type is application/json (or +json) is looked at; anything else is just { "contentType": "<type, 100 chars max>", "bytes": n };
//   * a JSON body becomes a key skeleton: every value is replaced by a type token ("<string>", "<number>", "<bool>", "<null>"), an array is its first element's skeleton plus a
//     count ("<n items>"), at most 4 levels deep and at most 40 keys, keys cut to 64 characters with control, bidi and zero-width characters replaced by "?";
//   * every leased credential value (ConnectorCredential.ScrubValues) and every secret-like key is removed from keys ("<redacted>"), so an upstream that echoes the secret in a
//     key name cannot get it into the row;
//   * the whole preview is at most 512 characters and always valid JSON: if it is too long the limits are tightened step by step until it fits (last resort {"truncated":true});
//   * no value, header, cookie or status text ever appears.
// ReadBoundedAsync reads at most the cap from the response stream and never buffers beyond it (a hostile target cannot make the Runner hold a large body for a preview).

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>Builds the response preview of a credentialed test.</summary>
public static class TestResponsePreview
{
    /// <summary>The most bytes of a response body a test reads.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>The longest preview text.</summary>
    public const int MaxPreviewLength = 512;

    // Relaxed escaping: the default HTML-safe encoder would write "<string>" as "<string>" and spend six characters per bracket against the 512 limit. The preview is data, shown as text.
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const int MaxKeyLength = 64;
    private const int MaxContentTypeLength = 100;

    /// <summary>Reads at most <paramref name="maxBytes"/> of a stream and reports whether more was available.</summary>
    /// <param name="stream">The response body.</param>
    /// <param name="maxBytes">The cap (default 64 KiB).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The bytes read (never more than the cap) and whether the body continued past the cap (the rest is not read).</returns>
    /// <remarks>Steps: read in small chunks into a bounded buffer; stop as soon as the cap is reached; one extra single-byte read says whether the body was longer.</remarks>
    public static async Task<(byte[] Data, bool Truncated)> ReadBoundedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (buffer.Length < maxBytes)
        {
            var want = (int)Math.Min(chunk.Length, maxBytes - buffer.Length);
            var read = await stream.ReadAsync(chunk.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return (buffer.ToArray(), false);
            }

            buffer.Write(chunk, 0, read);
        }

        var probe = new byte[1];
        var more = await stream.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) > 0;
        return (buffer.ToArray(), more);
    }

    /// <summary>Builds the preview text.</summary>
    /// <param name="body">The (bounded) body bytes read.</param>
    /// <param name="truncated">True when the body was longer than the bytes read.</param>
    /// <param name="contentType">The response's media type (without parameters), or null.</param>
    /// <param name="scrubValues">The leased credential's values to remove from keys.</param>
    /// <returns>A JSON text of at most 512 characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A missing or non-JSON media type, a truncated body or an unparsable body gives the type-and-length form only.
    /// 2. Otherwise render the skeleton with depth 4 and 40 keys; if the text is over 512 characters tighten (3 and 20, 2 and 10, 1 and 5) until it fits.
    /// 3. If nothing fits, {"truncated":true}.
    /// </remarks>
    public static string Build(ReadOnlySpan<byte> body, bool truncated, string? contentType, IReadOnlyList<string> scrubValues)
    {
        if (!IsJsonType(contentType) || truncated)
        {
            return TypeAndLength(contentType, body.Length, truncated);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            return TypeAndLength(contentType, body.Length, truncated);
        }

        using (document)
        {
            foreach (var (depth, keys) in new[] { (4, 40), (3, 20), (2, 10), (1, 5) })
            {
                var text = Render(document.RootElement, depth, keys, scrubValues);
                if (text.Length <= MaxPreviewLength)
                {
                    return text;
                }
            }
        }

        return "{\"truncated\":true}";
    }

    /// <summary>True for application/json and any +json media type.</summary>
    /// <param name="contentType">The media type.</param>
    /// <returns>True for a JSON type.</returns>
    public static bool IsJsonType(string? contentType) =>
        contentType is not null
        && (contentType.Equals("application/json", StringComparison.OrdinalIgnoreCase) || contentType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

    /// <summary>The form for everything that is not looked at: the sanitised media type and the number of bytes read.</summary>
    private static string TypeAndLength(string? contentType, int bytes, bool truncated)
    {
        var type = SafeType(contentType);
        var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("contentType", type);
            writer.WriteNumber("bytes", bytes);
            if (truncated)
            {
                writer.WriteBoolean("truncated", true);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The media type reduced to token characters and at most 100 characters; anything else is "unknown".</summary>
    private static string SafeType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return "unknown";
        }

        var type = contentType.Split(';')[0].Trim();
        if (type.Length == 0 || type.Length > MaxContentTypeLength || !type.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-' or '_'))
        {
            return "unknown";
        }

        return type.ToLowerInvariant();
    }

    /// <summary>Renders the skeleton of a document with the given limits.</summary>
    private static string Render(JsonElement root, int maxDepth, int maxKeys, IReadOnlyList<string> scrubValues)
    {
        var stream = new MemoryStream();
        var keysLeft = maxKeys;
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            WriteSkeleton(writer, root, 1, maxDepth, ref keysLeft, scrubValues);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes one element as its skeleton.</summary>
    private static void WriteSkeleton(Utf8JsonWriter writer, JsonElement element, int depth, int maxDepth, ref int keysLeft, IReadOnlyList<string> scrubValues)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (depth > maxDepth)
                {
                    writer.WriteStringValue("<object>");
                    return;
                }

                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    if (keysLeft <= 0)
                    {
                        writer.WriteBoolean("<more keys>", true);
                        break;
                    }

                    keysLeft--;
                    writer.WritePropertyName(SafeKey(property.Name, scrubValues));
                    WriteSkeleton(writer, property.Value, depth + 1, maxDepth, ref keysLeft, scrubValues);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                if (depth > maxDepth)
                {
                    writer.WriteStringValue("<array>");
                    return;
                }

                writer.WriteStartArray();
                var count = 0;
                var first = default(JsonElement);
                foreach (var item in element.EnumerateArray())
                {
                    if (count == 0)
                    {
                        first = item;
                    }

                    count++;
                }

                if (count > 0)
                {
                    WriteSkeleton(writer, first, depth + 1, maxDepth, ref keysLeft, scrubValues);
                }

                if (count > 1)
                {
                    writer.WriteStringValue("<" + count + " items>");
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue("<string>");
                break;
            case JsonValueKind.Number:
                writer.WriteStringValue("<number>");
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                writer.WriteStringValue("<bool>");
                break;
            default:
                writer.WriteStringValue("<null>");
                break;
        }
    }

    /// <summary>A key made safe to store: leased values and secret-like names are removed, control, bidi and zero-width characters become "?", and it is cut to 64 characters.</summary>
    internal static string SafeKey(string key, IReadOnlyList<string> scrubValues)
    {
        foreach (var value in scrubValues)
        {
            if (value.Length > 0 && key.Contains(value, StringComparison.Ordinal))
            {
                return "<redacted>";
            }
        }

        var sanitised = new StringBuilder(Math.Min(key.Length, MaxKeyLength));
        foreach (var c in key)
        {
            if (sanitised.Length >= MaxKeyLength)
            {
                break;
            }

            sanitised.Append(char.IsControl(c) || IsBidiOrZeroWidth(c) ? '?' : c);
        }

        var text = sanitised.ToString();
        var asObject = "{" + JsonSerializer.Serialize(key) + ":\"x\"}";
        var asValue = JsonSerializer.Serialize(new[] { key });
        return SecretLikeContent.FindPaths(asObject).Count > 0 || SecretLikeContent.FindPaths(asValue).Count > 0 ? "<redacted>" : text;
    }

    /// <summary>True for a bidirectional-control or zero-width character, which is replaced in preview keys so a key cannot reorder or hide text.</summary>
    private static bool IsBidiOrZeroWidth(char c) =>
        c is '​' or '‌' or '‍' or '‎' or '‏' or '⁠' or '﻿' || c is >= '‪' and <= '‮' || c is >= '⁦' and <= '⁩';
}
