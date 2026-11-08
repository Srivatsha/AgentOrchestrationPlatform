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
    };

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
                    WriteRedacted(writer, document.RootElement);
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
    private void WriteRedacted(Utf8JsonWriter writer, JsonElement element)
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
                        WriteRedacted(writer, property.Value);
                    }
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteRedacted(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(_filter.Redact(element.GetString() ?? string.Empty));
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

    /// <summary>
    /// True when the property name, lower-cased and without '-' or '_', contains a sensitive stem or ends with "token".
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <remarks>
    /// Steps:
    /// 1. Normalise: lower case, remove '-' and '_'.
    /// 2. Sensitive when it contains any stem (password, passwd, secret, apikey, authorization, credential, privatekey, connectionstring).
    /// 3. Sensitive when it ends with "token"; "tokenCount" and "maxTokens" do not.
    /// </remarks>
    internal static bool IsSensitiveKey(string name)
    {
        var normalised = name.Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();
        return normalised.EndsWith(SensitiveSuffix, StringComparison.Ordinal)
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
