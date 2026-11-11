// File: RunPayloadRedactor.cs
// The Gateway's JSON-aware redaction of run data (component-technical-specification.md section 22,
// "Redaction"). It owns only the JSON walk and the sensitive-key list; every substring pattern comes
// from the shared Observability filter through IRunTextRedactionFilter, so there is no second pattern
// list. Pure logic over its port, so it is unit-tested with a fake and with the real filter.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IRunPayloadRedactor"/>.</summary>
public sealed class RunPayloadRedactor : IRunPayloadRedactor
{
    /// <summary>What replaces the value of a sensitive property, whatever the value's type.</summary>
    public const string Placeholder = "[REDACTED]";

    /// <summary>Deepest nesting the walk accepts; deeper valid JSON is refused (fail closed) rather than leaked.</summary>
    private const int MaxDepth = 512;

    /// <summary>Stems a normalised property name (lower case, no '-' or '_') must CONTAIN to be sensitive.</summary>
    private static readonly string[] SensitiveStems =
    {
        "password", "passwd", "secret", "apikey", "authorization", "credential", "privatekey", "connectionstring",
        "webhookurl", "signature",
    };

    /// <summary>Suffix for the short stem "sig" (a "contains" test would flag "design" and "signal").</summary>
    private const string SigSuffix = "sig";

    /// <summary>Deepest chain of JSON-inside-a-string-inside-JSON the walk will unwrap; deeper is refused (fail closed).</summary>
    private const int MaxNestedStringDepth = 8;

    /// <summary>The suffix a normalised property name must END WITH to be sensitive (so tokenCount and maxTokens are not).</summary>
    private const string SensitiveSuffix = "token";

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IRunTextRedactionFilter _filter;
    private readonly ILogger<RunPayloadRedactor> _logger;

    /// <summary>Creates the redactor.</summary>
    /// <param name="filter">The shared text filter, through the Gateway adapter.</param>
    /// <param name="logger">Logs a warning (never the payload) when redaction fails.</param>
    public RunPayloadRedactor(IRunTextRedactionFilter filter, ILogger<RunPayloadRedactor> logger)
    {
        _filter = filter;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Null or empty returns unchanged.
    /// 2. Parse as JSON. If it parses, rewrite it: a property whose normalised name is sensitive gets
    ///    "[REDACTED]", every other string value goes through the filter, the raw text of every number
    ///    goes through the filter too (a number the filter changes becomes that redacted string),
    ///    everything else is copied.
    /// 3. If it does not parse and is not valid JSON, pass the whole text through the filter. Valid
    ///    JSON that is merely too deep for the walk is refused, because plain-text filtering would not
    ///    catch quoted keys.
    /// 4. Any exception returns null and logs a warning without the content.
    /// </remarks>
    public string? Redact(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return payload;
        }

        try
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
                    throw new InvalidOperationException("The payload is valid JSON nested too deeply to redact.");
                }

                return _filter.Redact(payload);
            }

            using (document)
            {
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream, WriterOptions))
                {
                    WriteRedacted(writer, document.RootElement, 0);
                }

                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Run data redaction failed; the field is withheld from the response ({Length} characters).", payload.Length);
            return null;
        }
    }

    /// <summary>Writes <paramref name="element"/> with sensitive values replaced and other strings filtered.</summary>
    /// <param name="writer">Destination.</param>
    /// <param name="element">The element to copy.</param>
    /// <param name="nestedDepth">How many JSON-in-string layers have been unwrapped to reach this element.</param>
    /// <remarks>
    /// Steps:
    /// 1. Objects: sensitive keys get the placeholder, other values recurse.
    /// 2. Arrays recurse; numbers go through the filter.
    /// 3. Strings: if the trimmed text starts with '{' or '[' and parses as JSON, redact it recursively and
    ///    write the result back as a string (a connector body is a JSON document held in a string);
    ///    otherwise filter it as text. Too many layers, or valid JSON too deep, throws so the field is withheld.
    /// </remarks>
    private void WriteRedacted(Utf8JsonWriter writer, JsonElement element, int nestedDepth)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (IsSensitiveKey(property.Name))
                    {
                        writer.WriteStringValue(Placeholder);
                    }
                    else
                    {
                        WriteRedacted(writer, property.Value, nestedDepth);
                    }
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteRedacted(writer, item, nestedDepth);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(RedactStringValue(element.GetString() ?? string.Empty, nestedDepth));
                break;
            case JsonValueKind.Number:
                var raw = element.GetRawText();
                var filtered = _filter.Redact(raw);
                if (string.Equals(filtered, raw, StringComparison.Ordinal))
                {
                    element.WriteTo(writer);
                }
                else
                {
                    writer.WriteStringValue(filtered);
                }

                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>Redacts one string value, unwrapping it first when it is itself a JSON object or array.</summary>
    /// <param name="value">The string value.</param>
    /// <param name="nestedDepth">JSON-in-string layers already unwrapped.</param>
    /// <returns>The redacted text (re-serialised JSON when the value was JSON).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Not starting with '{' or '[' after trimming: plain text filter.
    /// 2. Parse; a syntax failure (for example a truncated body) falls back to the text filter, whose
    ///    quote-tolerant assignment pattern is the backstop, unless the text is valid but too deep, which throws.
    /// 3. Parsed: more than the allowed layers throws; otherwise walk it and return the rewritten JSON.
    /// </remarks>
    private string RedactStringValue(string value, int nestedDepth)
    {
        var trimmed = value.AsSpan().Trim();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return _filter.Redact(value);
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
                throw new InvalidOperationException("A nested JSON string is nested too deeply to redact.");
            }

            return _filter.Redact(value);
        }

        using (nested)
        {
            if (nestedDepth >= MaxNestedStringDepth)
            {
                throw new InvalidOperationException("JSON strings are nested too many layers deep to redact.");
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                WriteRedacted(writer, nested.RootElement, nestedDepth + 1);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    /// <summary>
    /// True when the property name, lower-cased and without '-' or '_', contains a sensitive stem or ends with "token".
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <remarks>
    /// Steps:
    /// 1. Normalise: lower case, remove '-' and '_'.
    /// 2. Sensitive when it contains any stem (password, passwd, secret, apikey, authorization, credential, privatekey, connectionstring).
    /// 3. Sensitive when it ends with "token"; "tokenCount" and "maxTokens" do not.
    /// 4. Also sensitive when it contains "webhookurl" or "signature", or ends with "sig" ("signal" does not).
    /// </remarks>
    internal static bool IsSensitiveKey(string name)
    {
        var normalised = name.Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();
        return normalised.EndsWith(SensitiveSuffix, StringComparison.Ordinal)
            || normalised.EndsWith(SigSuffix, StringComparison.Ordinal)
            || SensitiveStems.Any(stem => normalised.Contains(stem, StringComparison.Ordinal));
    }

    /// <summary>Checks syntax only, with no nesting limit, so over-deep but valid JSON can be told from plain text.</summary>
    /// <param name="text">The text to check.</param>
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
