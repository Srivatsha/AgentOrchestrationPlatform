// File: ConnectionRules.cs
// Pure rules for connections and definition-backed tools (build-connector-framework, D4, D5):
//   * BaseUrlRule: C21, the base URL of a connection revision (scheme, userinfo, query, fragment, port, IP literal, allow-list).
//   * ConnectionParameterEvaluator: C22, parameter values checked against the definition's connection-parameters schema (a small,
//     offline subset of JSON Schema; no reference is ever followed) and against the secret rules of C9.
//   * CredentialPointerRule: C23, the credential target type and scope name shape.
//   * DefinitionToolSchemaDeriver: C30, the tool's input schema derived from the pinned operation's declared parameters.
// All errors are fixed text and masked paths; none echoes a submitted value.

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>The platform settings the base URL rule reads (Connectors:AllowInsecureHttp, Connectors:AllowedPorts, the host allow-list).</summary>
/// <param name="AllowInsecureHttp">True to allow http (only in Development and Test; default false).</param>
/// <param name="AllowedPorts">Allowed ports (default 443, plus 80 when http is allowed).</param>
/// <param name="IsHostAllowed">True when the host is on the platform allow-list (AgentToolkit:AllowedHosts).</param>
public sealed record BaseUrlPolicy(bool AllowInsecureHttp, IReadOnlySet<int> AllowedPorts, Func<string, bool> IsHostAllowed)
{
    /// <summary>True only for Development and Test, the two environments where configuration may enable plain http (CC-F11: a staging or custom-named environment must not send a credential over http).</summary>
    /// <param name="environmentName">The host environment name.</param>
    /// <returns>True when plain http may be enabled by configuration.</returns>
    public static bool IsHttpTolerated(string? environmentName) =>
        string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase)
        || string.Equals(environmentName, "Test", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Validates a connection revision's base URL (C21). No DNS lookup and no network access: shape and allow-list only.</summary>
public static class BaseUrlRule
{
    /// <summary>Checks a base URL.</summary>
    /// <param name="baseUrl">The submitted URL.</param>
    /// <param name="policy">The platform policy.</param>
    /// <returns>A stable code and fixed text, or null when acceptable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Length at most 2,048; must parse as an absolute URI.
    /// 2. Scheme https, or http only when the platform allows it.
    /// 3. No userinfo, query or fragment.
    /// 4. Port in the allowed list; host not an IP literal in a private or reserved range; host on the allow-list.
    /// </remarks>
    public static (string Code, string Message)? Check(string baseUrl, BaseUrlPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || baseUrl.Length > 2048 || baseUrl.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return ("BASE_URL_INVALID", "The base URL must be an absolute URL of at most 2,048 characters without spaces.");
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return ("BASE_URL_INVALID", "The base URL must be an absolute URL.");
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !policy.AllowInsecureHttp)
        {
            return ("BASE_URL_SCHEME", "The base URL must use https.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            return ("BASE_URL_SCHEME", "The base URL must use https.");
        }

        if (uri.UserInfo.Length > 0 || baseUrl.Contains('@'))
        {
            return ("BASE_URL_USERINFO", "The base URL must not carry a user name or password.");
        }

        if (uri.Query.Length > 0 || baseUrl.Contains('?'))
        {
            return ("BASE_URL_QUERY", "The base URL must not carry a query string.");
        }

        if (uri.Fragment.Length > 0 || baseUrl.Contains('#'))
        {
            return ("BASE_URL_FRAGMENT", "The base URL must not carry a fragment.");
        }

        if (!policy.AllowedPorts.Contains(uri.Port))
        {
            return ("BASE_URL_PORT", "The base URL's port is not allowed on this platform.");
        }

        var host = uri.Host.Trim('[', ']');
        if (IPAddress.TryParse(host, out var address) && IsPrivateOrReserved(address))
        {
            return ("BASE_URL_PRIVATE_ADDRESS", "The base URL must not point at a private or reserved address.");
        }

        if (!policy.IsHostAllowed(uri.Host))
        {
            return ("BASE_URL_HOST_NOT_ALLOWED", "The base URL's host is not on this platform's allow-list.");
        }

        return null;
    }

    /// <summary>True for loopback, unspecified, link-local, private, carrier-grade NAT, multicast, documentation and unique-local addresses.</summary>
    /// <param name="address">The literal address.</param>
    /// <returns>True when the address must never be a connection target.</returns>
    public static bool IsPrivateOrReserved(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        var b = address.GetAddressBytes();
        if (b.Length == 4)
        {
            return b[0] == 10 || b[0] == 127 || b[0] == 0 || b[0] >= 224
                || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127) || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2) || (b[0] == 198 && b[1] is 18 or 19)
                || (b[0] == 198 && b[1] == 51 && b[2] == 100) || (b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) || b[0] == 0xFF;
    }
}

/// <summary>The credential pointer rule of C23: a target type and a scope name, never a secret.</summary>
public static class CredentialPointerRule
{
    /// <summary>The credential target type of the HTTP engine (the Runner session provider's target type).</summary>
    public const string HttpApiTargetType = "HttpApi";

    /// <summary>True when the scope name has the allowed shape: the ONE shared rule (<see cref="AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule"/>), which is exactly what the Credential Broker accepts (CC-F10).</summary>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>True when well-formed.</returns>
    public static bool IsValidScopeName(string scopeName) => AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.IsValid(scopeName);
}

/// <summary>Checks connection parameter values against the definition's schema subset (C22). Offline: it never follows a reference.</summary>
public static class ConnectionParameterEvaluator
{
    /// <summary>Validates the values.</summary>
    /// <param name="schemaJson">The definition's connection-parameters schema.</param>
    /// <param name="valuesJson">The submitted parameters object.</param>
    /// <returns>Errors with masked paths and fixed text; empty when valid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The values must be a JSON object, and must carry no secret-like name or value (C9).
    /// 2. Walk the schema: type, required, properties, additionalProperties false, enum, minLength, maxLength, pattern
    ///    (non-backtracking, short timeout), minimum, maximum.
    /// 3. $ref and other keywords are ignored, never followed.
    /// </remarks>
    public static IReadOnlyList<ManifestError> Validate(string schemaJson, string valuesJson)
    {
        var errors = new List<ManifestError>();
        JsonDocument values;
        JsonDocument schema;
        try
        {
            values = JsonDocument.Parse(valuesJson, new JsonDocumentOptions { MaxDepth = 32 });
            schema = JsonDocument.Parse(schemaJson, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            errors.Add(new ManifestError("PARAMETERS_NOT_JSON", "$", "The parameters must be a JSON object."));
            return errors;
        }

        using (values)
        using (schema)
        {
            if (values.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new ManifestError("PARAMETERS_NOT_JSON", "$", "The parameters must be a JSON object."));
                return errors;
            }

            foreach (var secretPath in SecretLikeContent.FindPaths(valuesJson))
            {
                errors.Add(new ManifestError("LITERAL_SECRET", secretPath, "A parameter name or value looks like a secret; connections never hold secrets."));
            }

            Evaluate(schema.RootElement, values.RootElement, "$", 0, errors);
        }

        return errors;
    }

    /// <summary>Evaluates one value against one schema node.</summary>
    private static void Evaluate(JsonElement schema, JsonElement value, string path, int depth, List<ManifestError> errors)
    {
        if (depth > 16 || schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && !TypeMatches(type.GetString()!, value))
        {
            errors.Add(new ManifestError("PARAMETER_TYPE", path, $"The value must be of type {type.GetString()}."));
            return;
        }

        if (schema.TryGetProperty("enum", out var en) && en.ValueKind == JsonValueKind.Array && !en.EnumerateArray().Any(e => e.GetRawText() == value.GetRawText()))
        {
            errors.Add(new ManifestError("PARAMETER_ENUM", path, "The value is not one of the allowed values."));
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var text = value.GetString()!;
                if (schema.TryGetProperty("maxLength", out var max) && max.TryGetInt32(out var maxLength) && text.Length > maxLength)
                {
                    errors.Add(new ManifestError("PARAMETER_LENGTH", path, "The value is longer than allowed."));
                }

                if (schema.TryGetProperty("minLength", out var min) && min.TryGetInt32(out var minLength) && text.Length < minLength)
                {
                    errors.Add(new ManifestError("PARAMETER_LENGTH", path, "The value is shorter than allowed."));
                }

                if (schema.TryGetProperty("pattern", out var pattern) && pattern.ValueKind == JsonValueKind.String && SchemaRules.IsSafePattern(pattern.GetString()!))
                {
                    try
                    {
                        if (!new Regex(pattern.GetString()!, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).IsMatch(text))
                        {
                            errors.Add(new ManifestError("PARAMETER_PATTERN", path, "The value does not match the required pattern."));
                        }
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        errors.Add(new ManifestError("PARAMETER_PATTERN", path, "The value does not match the required pattern."));
                    }
                }

                break;
            case JsonValueKind.Number:
                if (value.TryGetDouble(out var number))
                {
                    if (schema.TryGetProperty("minimum", out var minimum) && minimum.TryGetDouble(out var lo) && number < lo)
                    {
                        errors.Add(new ManifestError("PARAMETER_RANGE", path, "The value is below the minimum."));
                    }

                    if (schema.TryGetProperty("maximum", out var maximum) && maximum.TryGetDouble(out var hi) && number > hi)
                    {
                        errors.Add(new ManifestError("PARAMETER_RANGE", path, "The value is above the maximum."));
                    }
                }

                break;
            case JsonValueKind.Object:
                var properties = schema.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object ? p : (JsonElement?)null;
                if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
                {
                    foreach (var name in required.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!))
                    {
                        if (!value.TryGetProperty(name, out _))
                        {
                            errors.Add(new ManifestError("PARAMETER_REQUIRED", $"{path}.{SecretLikeContent.MaskSegment(name, false)}", "A required parameter is missing."));
                        }
                    }
                }

                var closed = schema.TryGetProperty("additionalProperties", out var ap) && ap.ValueKind == JsonValueKind.False;
                foreach (var item in value.EnumerateObject())
                {
                    var childPath = $"{path}.{SecretLikeContent.MaskSegment(item.Name, false)}";
                    if (properties is { } props && props.TryGetProperty(item.Name, out var childSchema))
                    {
                        Evaluate(childSchema, item.Value, childPath, depth + 1, errors);
                    }
                    else if (closed)
                    {
                        errors.Add(new ManifestError("PARAMETER_UNKNOWN", childPath, "This parameter is not declared by the definition."));
                    }
                }

                break;
        }
    }

    /// <summary>True when the JSON value kind satisfies a JSON Schema type name.</summary>
    private static bool TypeMatches(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };
}

/// <summary>Derives a definition tool's input schema from the pinned operation (C30).</summary>
public static class DefinitionToolSchemaDeriver
{
    /// <summary>Builds the JSON Schema the model sees for one operation.</summary>
    /// <param name="operation">The operation of the pinned, validated manifest.</param>
    /// <param name="fixedNames">Names of parameters the tool fixes (S5): they are left out of the schema and of required, so the model neither sees nor sets them.</param>
    /// <returns>A closed object schema: declared, non-fixed parameters only, additionalProperties false.</returns>
    /// <remarks>
    /// Steps:
    /// 1. One property per declared, non-fixed parameter with its type, description, enum, maxLength (default 1,024 for strings) and pattern.
    /// 2. required lists the required parameters; additionalProperties is false, so an undeclared key is refused by the argument validator.
    /// </remarks>
    public static string Derive(ManifestOperation operation, IReadOnlySet<string>? fixedNames = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            writer.WriteBoolean("additionalProperties", false);
            writer.WriteStartObject("properties");
            foreach (var parameter in operation.Parameters.Where(p => fixedNames is null || !fixedNames.Contains(p.Name)))
            {
                writer.WriteStartObject(parameter.Name);
                writer.WriteString("type", parameter.Type);
                if (!string.IsNullOrEmpty(parameter.Description))
                {
                    writer.WriteString("description", parameter.Description);
                }

                if (parameter.Enum is { Count: > 0 })
                {
                    writer.WriteStartArray("enum");
                    foreach (var raw in parameter.Enum)
                    {
                        using var token = JsonDocument.Parse(raw);
                        token.RootElement.WriteTo(writer);
                    }

                    writer.WriteEndArray();
                }

                if (parameter.Type == "string")
                {
                    writer.WriteNumber("maxLength", parameter.MaxLength ?? ConnectorLimits.MaxParameterLength);
                    if (parameter.Pattern is not null)
                    {
                        writer.WriteString("pattern", parameter.Pattern);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteStartArray("required");
            foreach (var parameter in operation.Parameters.Where(p => p.Required && (fixedNames is null || !fixedNames.Contains(p.Name))))
            {
                writer.WriteStringValue(parameter.Name);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The invariant-culture helper for numbers in messages (kept here so no culture leaks into schemas).</summary>
    /// <param name="value">The number.</param>
    /// <returns>The invariant text.</returns>
    public static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
