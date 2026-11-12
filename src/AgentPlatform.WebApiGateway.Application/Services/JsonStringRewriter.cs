// File: JsonStringRewriter.cs
// build-asset-secrets: one JSON-aware text rewriter shared by secret masking and URL query removal, so the
// two walk payloads the same way the existing redactor does: a payload that is JSON is rewritten string by
// string (a string that is itself a JSON object or array is unwrapped, rewritten and written back as a
// string, up to a fixed number of layers); anything else is rewritten as plain text. It throws for valid
// JSON that is nested too deeply to walk, and for too many string layers; callers turn any exception into
// "withhold" (fail closed). Property names are rewritten with the same string function, because a secret
// or URL can sit in a key too.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Applies a string function to every string in a JSON payload, including JSON held in strings.</summary>
internal static class JsonStringRewriter
{
    /// <summary>Deepest nesting the walk accepts.</summary>
    private const int MaxDepth = 512;

    /// <summary>Deepest chain of JSON-inside-a-string-inside-JSON the walk will unwrap.</summary>
    private const int MaxNestedStringDepth = 8;

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Rewrites a payload.
    /// </summary>
    /// <param name="payload">A non-empty payload: JSON, or plain text.</param>
    /// <param name="rewriteText">Maps one string (a value, a key, or the whole plain-text payload) to its replacement.</param>
    /// <param name="rewriteNumber">Maps the raw text of a JSON number to a replacement string, or null to keep the number; may be null.</param>
    /// <returns>The rewritten text.</returns>
    /// <exception cref="InvalidOperationException">The payload is valid JSON nested too deeply, or has too many string layers.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Try to parse the payload as JSON. If it does not parse and is not valid JSON, it is plain text: apply the function.
    ///    Valid JSON that is only too deep throws.
    /// 2. Otherwise write it back with every key and string value rewritten and, when asked, numbers replaced.
    /// 3. A string value that trims to start with { or [ and parses is rewritten recursively and written back
    ///    as a string; if it does not parse it is plain text.
    /// </remarks>
    public static string Rewrite(string payload, Func<string, string> rewriteText, Func<string, string?>? rewriteNumber)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = MaxDepth });
        }
        catch (JsonException)
        {
            if (IsValidJson(payload))
            {
                throw new InvalidOperationException("The payload is valid JSON nested too deeply to rewrite.");
            }

            return rewriteText(payload);
        }

        using (document)
        {
            return Write(document.RootElement, rewriteText, rewriteNumber, 0);
        }
    }

    /// <summary>Writes one element to a string using the rewrite functions.</summary>
    private static string Write(JsonElement element, Func<string, string> rewriteText, Func<string, string?>? rewriteNumber, int nestedDepth)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            WriteElement(writer, element, rewriteText, rewriteNumber, nestedDepth);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Copies an element, rewriting keys, strings and (optionally) numbers.</summary>
    private static void WriteElement(Utf8JsonWriter writer, JsonElement element, Func<string, string> rewriteText, Func<string, string?>? rewriteNumber, int nestedDepth)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(rewriteText(property.Name));
                    WriteElement(writer, property.Value, rewriteText, rewriteNumber, nestedDepth);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteElement(writer, item, rewriteText, rewriteNumber, nestedDepth);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(RewriteStringValue(element.GetString() ?? string.Empty, rewriteText, rewriteNumber, nestedDepth));
                break;
            case JsonValueKind.Number:
                var replacement = rewriteNumber?.Invoke(element.GetRawText());
                if (replacement is null)
                {
                    element.WriteTo(writer);
                }
                else
                {
                    writer.WriteStringValue(replacement);
                }

                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>Rewrites one string value, unwrapping it first when it is itself a JSON object or array.</summary>
    private static string RewriteStringValue(string value, Func<string, string> rewriteText, Func<string, string?>? rewriteNumber, int nestedDepth)
    {
        var trimmed = value.AsSpan().Trim();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return rewriteText(value);
        }

        JsonDocument nested;
        try
        {
            nested = JsonDocument.Parse(trimmed.ToString(), new JsonDocumentOptions { MaxDepth = MaxDepth });
        }
        catch (JsonException)
        {
            if (IsValidJson(value))
            {
                throw new InvalidOperationException("A nested JSON string is nested too deeply to rewrite.");
            }

            return rewriteText(value);
        }

        using (nested)
        {
            if (nestedDepth >= MaxNestedStringDepth)
            {
                throw new InvalidOperationException("JSON strings are nested too many layers deep to rewrite.");
            }

            return Write(nested.RootElement, rewriteText, rewriteNumber, nestedDepth + 1);
        }
    }

    /// <summary>Checks syntax only, with no nesting limit, so over-deep but valid JSON can be told from plain text.</summary>
    private static bool IsValidJson(string text)
    {
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = int.MaxValue });
            while (reader.Read())
            {
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
