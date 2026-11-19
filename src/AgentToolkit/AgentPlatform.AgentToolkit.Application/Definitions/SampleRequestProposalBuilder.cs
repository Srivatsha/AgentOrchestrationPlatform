// File: SampleRequestProposalBuilder.cs
// Turns the ONE response of a wizard "sample request" into a PROPOSAL of an operation (connection-wizard.md section 5.4, control W15). A proposal holds structure only:
//   * method (GET), the path as a TEMPLATE: a segment that is all digits, a UUID or 16 or more hexadecimal characters becomes {p1}, {p2}, ... with a type (integer or string);
//   * the query parameters as NAMES and inferred TYPES only (integer, number, boolean, string); no value of the URL is kept;
//   * a JSON Schema of TYPES built from the response body (depth at most 5, at most 200 properties), keys sanitised and scrubbed exactly as the test preview does (control,
//     bidi and zero-width characters replaced, secret-like names and every leased credential value removed). A body that is not JSON, was cut at the read cap or cannot be
//     parsed gives no response schema.
// No value from the URL or from the response is ever stored. The Platform API passes the proposal through the manifest validator before it becomes part of a Draft.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>Builds the proposal JSON of a sample request.</summary>
public static class SampleRequestProposalBuilder
{
    /// <summary>The deepest level of the response schema.</summary>
    public const int MaxDepth = 5;

    /// <summary>The most properties in the response schema.</summary>
    public const int MaxProperties = 200;

    private static readonly Regex Digits = new("^[0-9]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Uuid = new("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex LongHex = new("^[0-9a-fA-F]{16,}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex IntegerText = new("^-?[0-9]{1,18}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex NumberText = new("^-?[0-9]{1,18}\\.[0-9]{1,18}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Builds the proposal.</summary>
    /// <param name="method">GET or HEAD (what the sample used).</param>
    /// <param name="pathAndQuery">The validated path and optional query (it passed <see cref="TestRequestPathRule"/>).</param>
    /// <param name="body">The bounded response body bytes (up to 64 KiB), possibly empty.</param>
    /// <param name="truncated">True when the body was longer than the bytes read.</param>
    /// <param name="contentType">The response media type, or null.</param>
    /// <param name="scrubValues">Leased credential values to remove from keys.</param>
    /// <returns>The proposal as JSON text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Split the path from the query; replace identifier-looking path segments by numbered parameters (the literal segment is dropped).
    /// 2. Keep each query name with a type inferred from its value, and drop the value.
    /// 3. For a complete JSON body, write a type schema (depth and property budgets, sanitised keys); otherwise omit it.
    /// </remarks>
    public static string Build(string method, string pathAndQuery, ReadOnlySpan<byte> body, bool truncated, string? contentType, IReadOnlyList<string> scrubValues)
    {
        var queryStart = pathAndQuery.IndexOf('?');
        var path = queryStart < 0 ? pathAndQuery : pathAndQuery[..queryStart];
        var query = queryStart < 0 ? string.Empty : pathAndQuery[(queryStart + 1)..];

        var template = new StringBuilder();
        var pathParameters = new List<(string Name, string Type)>();
        foreach (var segment in path.Split('/', StringSplitOptions.None))
        {
            if (template.Length == 0 && segment.Length == 0)
            {
                continue; // the part before the leading slash
            }

            template.Append('/');
            if (segment.Length == 0)
            {
                continue;
            }

            if (Digits.IsMatch(segment) && segment.Length <= 18)
            {
                var name = "p" + (pathParameters.Count + 1);
                pathParameters.Add((name, "integer"));
                template.Append('{').Append(name).Append('}');
            }
            else if (Uuid.IsMatch(segment) || LongHex.IsMatch(segment) || Digits.IsMatch(segment))
            {
                var name = "p" + (pathParameters.Count + 1);
                pathParameters.Add((name, "string"));
                template.Append('{').Append(name).Append('}');
            }
            else
            {
                template.Append(segment);
            }
        }

        if (template.Length == 0)
        {
            template.Append('/');
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("method", string.Equals(method, "HEAD", StringComparison.Ordinal) ? "HEAD" : "GET");
            writer.WriteString("path", template.ToString());
            writer.WriteStartArray("pathParameters");
            foreach (var (name, type) in pathParameters)
            {
                writer.WriteStartObject();
                writer.WriteString("name", name);
                writer.WriteString("type", type);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("queryParameters");
            if (query.Length > 0)
            {
                foreach (var pair in query.Split('&'))
                {
                    var eq = pair.IndexOf('=');
                    var name = eq < 0 ? pair : pair[..eq];
                    var value = eq < 0 ? string.Empty : SafeUnescape(pair[(eq + 1)..]);
                    writer.WriteStartObject();
                    writer.WriteString("name", name);
                    writer.WriteString("type", InferType(value));
                    writer.WriteEndObject();
                }
            }

            writer.WriteEndArray();
            WriteResponseSchema(writer, body, truncated, contentType, scrubValues);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes "responseSchema" when the body is a complete JSON document, else nothing.</summary>
    private static void WriteResponseSchema(Utf8JsonWriter writer, ReadOnlySpan<byte> body, bool truncated, string? contentType, IReadOnlyList<string> scrubValues)
    {
        if (truncated || body.Length == 0 || !TestResponsePreview.IsJsonType(contentType))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
            writer.WritePropertyName("responseSchema");
            var budget = MaxProperties;
            WriteSchema(writer, document.RootElement, 1, ref budget, scrubValues);
        }
        catch (JsonException)
        {
            // An unparsable body gives a proposal without a response shape; nothing of it is kept.
        }
    }

    /// <summary>Writes the type schema of one element.</summary>
    private static void WriteSchema(Utf8JsonWriter writer, JsonElement element, int depth, ref int budget, IReadOnlyList<string> scrubValues)
    {
        writer.WriteStartObject();
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteString("type", "object");
                if (depth < MaxDepth)
                {
                    writer.WriteStartObject("properties");
                    foreach (var property in element.EnumerateObject())
                    {
                        if (budget <= 0)
                        {
                            break;
                        }

                        budget--;
                        var key = TestResponsePreview.SafeKey(property.Name, scrubValues);
                        if (key == "<redacted>")
                        {
                            continue;
                        }

                        writer.WritePropertyName(key);
                        WriteSchema(writer, property.Value, depth + 1, ref budget, scrubValues);
                    }

                    writer.WriteEndObject();
                }

                break;
            case JsonValueKind.Array:
                writer.WriteString("type", "array");
                if (depth < MaxDepth && element.GetArrayLength() > 0)
                {
                    writer.WritePropertyName("items");
                    WriteSchema(writer, element[0], depth + 1, ref budget, scrubValues);
                }

                break;
            case JsonValueKind.String:
                writer.WriteString("type", "string");
                break;
            case JsonValueKind.Number:
                writer.WriteString("type", element.TryGetInt64(out _) ? "integer" : "number");
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                writer.WriteString("type", "boolean");
                break;
            default:
                writer.WriteString("type", "null");
                break;
        }

        writer.WriteEndObject();
    }

    /// <summary>The type a query value suggests.</summary>
    private static string InferType(string value) =>
        IntegerText.IsMatch(value) ? "integer"
        : NumberText.IsMatch(value) ? "number"
        : string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ? "boolean"
        : "string";

    /// <summary>URL-decodes a path segment; text that is not valid percent-encoding is returned unchanged.</summary>
    private static string SafeUnescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }
}
