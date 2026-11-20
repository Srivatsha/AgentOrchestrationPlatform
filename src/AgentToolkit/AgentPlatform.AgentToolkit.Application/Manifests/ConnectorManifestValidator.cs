// File: ConnectorManifestValidator.cs
// The ONE validator of a connector definition manifest (build-connector-framework, threat model D3). It is used at draft save, import,
// publish, tool pin and, in part 2, by the Runner when it loads a manifest (C32). The published JSON Schema
// (docs/connectors/connector-manifest.schema.json) documents the shape, but the schema alone is not sufficient: this class enforces
// every rule in code:
//   C7  engine and provider must be registered          C8  GET or HEAD only, side effect derived (Read), never set by hand
//   C9  no literal secret anywhere; auth holds only a type, a placement and a hint
//   C10 path templates are paths                          C11 static headers only, a forbidden list, no header/body parameters
//   C12 no remote schema references                       C13 size, depth, count, pattern and timeout limits
//   C16 icon from a fixed list, plain-text display fields C22 connection parameters cannot declare secrets
// Errors carry a stable code and a masked JSON path (SecretLikeContent.MaskSegment), never a value, so a secret in a rejected
// manifest is never echoed back, logged or stored in an error.

using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>Validates connector manifests. Stateless and thread-safe.</summary>
public sealed class ConnectorManifestValidator
{
    private static readonly Regex KeyPattern = new("^[a-z][a-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex NamePattern = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex HeaderNamePattern = new("^[A-Za-z0-9-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ProviderPattern = new("^[A-Za-z][A-Za-z0-9_.-]{0,99}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly string[] TopLevelKeys = { "manifestVersion", "engine", "provider", "version", "display", "auth", "connectionParameters", "headers", "rateLimits", "timeoutSeconds", "operations" };
    private static readonly string[] AuthTypes = { "none", "apiKey", "bearer", "basic", "oauth2ClientCredentials", AuthPlacements.DatabaseLoginType };
    private static readonly string[] ParameterTypes = { "string", "integer", "number", "boolean" };
    private static readonly string[] PagingTypes = { "cursor", "offset", "link" };

    private static readonly HashSet<string> ForbiddenHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "Content-Length", "Transfer-Encoding", "Connection",
        "Proxy-Connection", "Upgrade", "TE", "Forwarded", "X-Real-IP", "traceparent", "tracestate", "baggage",
    };

    /// <summary>Validates a manifest and parses it.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <param name="engines">The engines and providers this host has registered (C7).</param>
    /// <param name="definitionEngine">When given, the manifest's engine must equal it (a definition's engine never changes).</param>
    /// <param name="definitionProvider">When given, the manifest's provider must equal it.</param>
    /// <returns>All errors found, or the parsed manifest. Error text never contains a submitted value.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an oversized text (C13) and anything that is not JSON within depth 64.
    /// 2. Check the top-level keys against the allow-list, then engine and provider against the registry (C7) and the definition.
    /// 3. Check display (C16), the auth block (C9), the connection parameters schema (C12, C13, C22), the static headers (C11),
    ///    the limits (C13) and every operation (C8, C10, C11, C13, C30).
    /// 4. Scan the whole manifest, with the auth block removed, for secret-like names and values (C9).
    /// 5. Return the errors, or the parsed model when there are none.
    /// </remarks>
    public ManifestValidationResult Validate(string manifestJson, RegisteredEngines engines, string? definitionEngine = null, string? definitionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(engines);
        var errors = new List<ManifestError>();
        if (manifestJson.Length > ConnectorLimits.MaxManifestCharacters)
        {
            errors.Add(new ManifestError("MANIFEST_TOO_LARGE", "$", "The manifest is larger than 512 K characters."));
            return new ManifestValidationResult(errors, null);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(manifestJson, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            errors.Add(new ManifestError("MANIFEST_NOT_JSON", "$", "The manifest is not valid JSON within a nesting depth of 64."));
            return new ManifestValidationResult(errors, null);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new ManifestError("MANIFEST_NOT_OBJECT", "$", "The manifest must be a JSON object."));
                return new ManifestValidationResult(errors, null);
            }

            CheckKeys(root, "$", TopLevelKeys, errors);
            if (!root.TryGetProperty("manifestVersion", out var mv) || mv.ValueKind != JsonValueKind.Number || !mv.TryGetInt32(out var mvInt) || mvInt != 1)
            {
                errors.Add(new ManifestError("MANIFEST_VERSION", "$.manifestVersion", "manifestVersion must be the number 1."));
            }

            var engine = ReadString(root, "engine", "$", 50, true, errors) ?? string.Empty;
            var provider = ReadString(root, "provider", "$", 100, true, errors) ?? string.Empty;
            var version = ReadString(root, "version", "$", 50, true, errors) ?? string.Empty;
            CheckEngine(engine, provider, engines, definitionEngine, definitionProvider, errors);

            var (name, description, icon) = CheckDisplay(root, errors);
            var auth = CheckAuth(root, errors);
            var parametersSchema = CheckConnectionParameters(root, errors);
            var headers = CheckHeaders(root, errors);
            var rpm = ReadOptionalInt(root, "rateLimits", "requestsPerMinute", 1, ConnectorLimits.PlatformMaxRequestsPerMinute, "RATE_LIMIT_TOO_HIGH", errors, requireObject: true);
            var timeout = ReadOptionalIntTop(root, "timeoutSeconds", 1, ConnectorLimits.PlatformMaxTimeoutSeconds, "TIMEOUT_TOO_HIGH", errors);
            var operations = CheckOperations(root, engine, errors);

            var withoutAuth = RemoveProperty(root, "auth");
            foreach (var secretPath in SecretLikeContent.FindPaths(withoutAuth))
            {
                errors.Add(new ManifestError("LITERAL_SECRET", secretPath, "A property name or value looks like a secret; a manifest never holds secrets."));
            }

            if (errors.Count > 0)
            {
                return new ManifestValidationResult(errors, null);
            }

            return new ManifestValidationResult(
                errors,
                new ConnectorManifest(engine, provider, version, name, description, icon, auth!, parametersSchema, headers, rpm, timeout, operations));
        }
    }

    /// <summary>Checks the engine and provider against the registry and the owning definition (C7).</summary>
    private static void CheckEngine(string engine, string provider, RegisteredEngines engines, string? definitionEngine, string? definitionProvider, List<ManifestError> errors)
    {
        if (engine.Length == 0 || provider.Length == 0)
        {
            return;
        }

        if (!engines.IsEngineAvailable(engine))
        {
            errors.Add(new ManifestError("ENGINE_NOT_AVAILABLE", "$.engine", "The engine is not registered on this platform."));
        }
        else if (!ProviderPattern.IsMatch(provider) || !engines.IsProviderAvailable(engine, provider))
        {
            errors.Add(new ManifestError("PROVIDER_NOT_AVAILABLE", "$.provider", "The provider is not registered for this engine."));
        }

        if (definitionEngine is not null && !string.Equals(engine, definitionEngine, StringComparison.Ordinal))
        {
            errors.Add(new ManifestError("ENGINE_MISMATCH", "$.engine", "The engine of a definition cannot change."));
        }

        if (definitionProvider is not null && !string.Equals(provider, definitionProvider, StringComparison.Ordinal))
        {
            errors.Add(new ManifestError("PROVIDER_MISMATCH", "$.provider", "The provider of a definition cannot change."));
        }
    }

    /// <summary>Checks the display block: plain-text lengths and the fixed icon list (C16).</summary>
    private static (string Name, string Description, string Icon) CheckDisplay(JsonElement root, List<ManifestError> errors)
    {
        if (!root.TryGetProperty("display", out var display) || display.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("DISPLAY_REQUIRED", "$.display", "display is required and must be an object."));
            return (string.Empty, string.Empty, string.Empty);
        }

        CheckKeys(display, "$.display", new[] { "name", "description", "iconKey" }, errors);
        var name = ReadString(display, "name", "$.display", 200, true, errors) ?? string.Empty;
        var description = ReadString(display, "description", "$.display", ConnectorLimits.MaxDescription, false, errors) ?? string.Empty;
        var icon = ReadString(display, "iconKey", "$.display", 50, false, errors) ?? "generic";
        if (!ConnectorLimits.IconKeys.Contains(icon))
        {
            errors.Add(new ManifestError("ICON_KEY_INVALID", "$.display.iconKey", "iconKey must be one of the fixed icon keys; URLs and images are not accepted."));
        }

        return (name, description, icon);
    }

    /// <summary>Checks the auth block: only type, placement and a hint, never a value (C9).</summary>
    private static ManifestAuth? CheckAuth(JsonElement root, List<ManifestError> errors)
    {
        if (!root.TryGetProperty("auth", out var auth))
        {
            return new ManifestAuth("none", null, null, null);
        }

        if (auth.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("AUTH_INVALID", "$.auth", "auth must be an object."));
            return null;
        }

        foreach (var property in auth.EnumerateObject())
        {
            if (property.Name is not ("type" or "placement" or "credentialScopeHint"))
            {
                errors.Add(new ManifestError("AUTH_KEY_NOT_ALLOWED", $"$.auth.{SecretLikeContent.MaskSegment(property.Name, true)}", "auth may hold only type, placement and credentialScopeHint."));
            }
        }

        var type = ReadString(auth, "type", "$.auth", 50, true, errors) ?? "none";
        if (!AuthTypes.Contains(type, StringComparer.Ordinal))
        {
            errors.Add(new ManifestError("AUTH_TYPE_INVALID", "$.auth.type", "auth.type must be none, apiKey, bearer, basic, oauth2ClientCredentials or databaseLogin."));
        }

        var hint = ReadString(auth, "credentialScopeHint", "$.auth", 200, false, errors);
        string? placeIn = null;
        string? placeName = null;
        if (auth.TryGetProperty("placement", out var placement))
        {
            if (placement.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement", "placement must be an object."));
            }
            else
            {
                CheckKeys(placement, "$.auth.placement", new[] { "in", "name" }, errors);
                placeIn = ReadString(placement, "in", "$.auth.placement", 20, true, errors);

                // database-login (build-connector-credentials) carries the secret fields username and password to a relational engine; it has no name.
                var isDatabaseLogin = string.Equals(placeIn, AuthPlacements.DatabaseLogin, StringComparison.Ordinal);
                placeName = ReadString(placement, "name", "$.auth.placement", 64, !isDatabaseLogin, errors);
                if (placeIn is not null and not (AuthPlacements.Header or AuthPlacements.Query or AuthPlacements.DatabaseLogin))
                {
                    errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement.in", "placement.in must be header, query or database-login."));
                }

                if (isDatabaseLogin && placement.TryGetProperty("name", out _))
                {
                    errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement.name", "A database-login placement has no name."));
                }

                if (isDatabaseLogin && type != AuthPlacements.DatabaseLoginType)
                {
                    errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement.in", "database-login placement needs auth.type databaseLogin."));
                }

                if (placeName is not null && !HeaderNamePattern.IsMatch(placeName))
                {
                    errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement.name", "placement.name must be 1 to 64 letters, digits or hyphens."));
                }
                else if (placeName is not null && placeIn == "header" && ForbiddenHeaders.Contains(placeName))
                {
                    errors.Add(new ManifestError("HEADER_FORBIDDEN", "$.auth.placement.name", "That header name is reserved by the platform."));
                }
            }
        }
        else if (type == "apiKey")
        {
            errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement", "apiKey auth needs a placement."));
        }

        if (type == AuthPlacements.DatabaseLoginType)
        {
            // The type implies its placement; a databaseLogin manifest that omits the placement block is the same manifest.
            if (placeIn is not null && placeIn != AuthPlacements.DatabaseLogin)
            {
                errors.Add(new ManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement.in", "auth.type databaseLogin needs the database-login placement."));
            }

            placeIn = AuthPlacements.DatabaseLogin;
        }

        return new ManifestAuth(type, placeIn, placeName, hint);
    }

    /// <summary>Checks the connection-parameters schema (C12, C13, C22) and returns it as text.</summary>
    private static string CheckConnectionParameters(JsonElement root, List<ManifestError> errors)
    {
        if (!root.TryGetProperty("connectionParameters", out var schema))
        {
            return "{\"type\":\"object\",\"additionalProperties\":false}";
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("SCHEMA_INVALID", "$.connectionParameters", "connectionParameters must be a JSON Schema object."));
            return "{}";
        }

        SchemaRules.Check(schema, "$.connectionParameters", errors, forbidSecretProperties: true);
        return schema.GetRawText();
    }

    /// <summary>Checks the static headers (C11): names, lengths, no CR/LF, forbidden names.</summary>
    private static IReadOnlyDictionary<string, string> CheckHeaders(JsonElement root, List<ManifestError> errors)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("headers", out var element))
        {
            return headers;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("HEADERS_INVALID", "$.headers", "headers must be an object of name to text."));
            return headers;
        }

        foreach (var header in element.EnumerateObject())
        {
            var path = $"$.headers.{SecretLikeContent.MaskSegment(header.Name, false)}";
            if (!HeaderNamePattern.IsMatch(header.Name))
            {
                errors.Add(new ManifestError("HEADER_NAME_INVALID", path, "A header name must be 1 to 64 letters, digits or hyphens."));
                continue;
            }

            if (ForbiddenHeaders.Contains(header.Name) || header.Name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new ManifestError("HEADER_FORBIDDEN", path, "That header name is reserved by the platform."));
                continue;
            }

            var value = header.Value.ValueKind == JsonValueKind.String ? header.Value.GetString()! : null;
            if (value is null || value.Length > 256 || value.Contains('\r') || value.Contains('\n') || value.Any(char.IsControl))
            {
                errors.Add(new ManifestError("HEADER_VALUE_INVALID", path, "A header value must be literal text of at most 256 characters without line breaks."));
                continue;
            }

            headers[header.Name] = value;
        }

        return headers;
    }

    /// <summary>Checks every operation (C8, C10, C13, C30) and returns the parsed list.</summary>
    private static IReadOnlyList<ManifestOperation> CheckOperations(JsonElement root, string engine, List<ManifestError> errors)
    {
        var result = new List<ManifestOperation>();
        if (!root.TryGetProperty("operations", out var operations) || operations.ValueKind != JsonValueKind.Array)
        {
            errors.Add(new ManifestError("OPERATIONS_REQUIRED", "$.operations", "operations is required and must be an array."));
            return result;
        }

        var count = operations.GetArrayLength();
        if (count == 0 && !string.Equals(engine, BrowserDefinitionRules.EngineType, StringComparison.Ordinal))
        {
            errors.Add(new ManifestError("OPERATIONS_REQUIRED", "$.operations", "A definition needs at least one operation."));
        }

        if (count > 0 && string.Equals(engine, BrowserDefinitionRules.EngineType, StringComparison.Ordinal))
        {
            errors.Add(new ManifestError("OPERATIONS_NOT_ALLOWED", "$.operations", "A Browser definition declares no operations; its operations are the engine's own."));
            return result;
        }

        if (count > ConnectorLimits.MaxOperations)
        {
            errors.Add(new ManifestError("TOO_MANY_OPERATIONS", "$.operations", "A manifest may hold at most 200 operations."));
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var operation in operations.EnumerateArray())
        {
            var path = $"$.operations[{index++}]";
            var parsed = CheckOperation(operation, path, errors);
            if (parsed is null)
            {
                continue;
            }

            if (!seen.Add(parsed.Key))
            {
                errors.Add(new ManifestError("OPERATION_KEY_DUPLICATE", path + ".key", "Operation keys must be unique."));
            }

            result.Add(parsed);
        }

        return result;
    }

    /// <summary>Checks one operation object.</summary>
    private static ManifestOperation? CheckOperation(JsonElement operation, string path, List<ManifestError> errors)
    {
        if (operation.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("OPERATION_INVALID", path, "An operation must be an object."));
            return null;
        }

        CheckKeys(operation, path, new[] { "key", "displayName", "category", "description", "sideEffect", "risk", "http", "parameters", "outputSchema", "paging", "timeoutSeconds", "limit" }, errors);
        var key = ReadString(operation, "key", path, 64, true, errors) ?? string.Empty;
        if (key.Length > 0 && !KeyPattern.IsMatch(key))
        {
            errors.Add(new ManifestError("OPERATION_KEY_INVALID", path + ".key", "An operation key must match ^[a-z][a-z0-9_]{0,63}$."));
        }

        var displayName = ReadString(operation, "displayName", path, 200, true, errors) ?? string.Empty;
        var category = ReadString(operation, "category", path, 100, false, errors) ?? "General";
        var description = ReadString(operation, "description", path, ConnectorLimits.MaxDescription, false, errors) ?? string.Empty;

        // C8: the side effect is derived (Read). A manifest may restate it, never change it.
        if (operation.TryGetProperty("sideEffect", out var side) && !(side.ValueKind == JsonValueKind.String && side.GetString() == "Read"))
        {
            errors.Add(new ManifestError("WRITE_NOT_SUPPORTED", path + ".sideEffect", "Only read operations are supported; sideEffect cannot be anything but Read."));
        }

        if (operation.TryGetProperty("risk", out var risk) && !(risk.ValueKind == JsonValueKind.String && risk.GetString() is "Normal" or "High"))
        {
            errors.Add(new ManifestError("RISK_INVALID", path + ".risk", "risk must be Normal or High."));
        }

        var (method, templatePath, recordsPath) = CheckHttp(operation, path, errors);
        var parameters = CheckParameters(operation, path, templatePath, errors);

        string? outputSchema = null;
        if (operation.TryGetProperty("outputSchema", out var output))
        {
            if (output.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new ManifestError("SCHEMA_INVALID", path + ".outputSchema", "outputSchema must be a JSON Schema object."));
            }
            else
            {
                SchemaRules.Check(output, path + ".outputSchema", errors, forbidSecretProperties: false);
                outputSchema = output.GetRawText();
            }
        }

        var paging = CheckPaging(operation, path, parameters, errors);
        var timeout = ReadOptionalIntTop(operation, "timeoutSeconds", 1, ConnectorLimits.PlatformMaxTimeoutSeconds, "TIMEOUT_TOO_HIGH", errors, path);
        var limit = ReadOptionalIntTop(operation, "limit", 1, ConnectorLimits.MaxRecordsPerCall, "LIMIT_TOO_HIGH", errors, path);
        return new ManifestOperation(key, displayName, category, description, method, templatePath, recordsPath, parameters, outputSchema, paging, timeout, limit);
    }

    /// <summary>Checks the http binding: method (C8) and path template (C10) and the records pointer.</summary>
    private static (string Method, string Path, string RecordsPath) CheckHttp(JsonElement operation, string path, List<ManifestError> errors)
    {
        if (!operation.TryGetProperty("http", out var http) || http.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("HTTP_REQUIRED", path + ".http", "An HTTP operation needs an http object with method and path."));
            return (string.Empty, string.Empty, string.Empty);
        }

        CheckKeys(http, path + ".http", new[] { "method", "path", "recordsPath" }, errors);
        var method = ReadString(http, "method", path + ".http", 16, true, errors) ?? string.Empty;
        if (method.Length > 0 && method is not ("GET" or "HEAD"))
        {
            errors.Add(new ManifestError("METHOD_NOT_ALLOWED", path + ".http.method", "Only GET and HEAD are supported; write operations are not allowed."));
        }

        var template = ReadString(http, "path", path + ".http", 1024, true, errors) ?? string.Empty;
        var recordsPath = ReadString(http, "recordsPath", path + ".http", 512, false, errors) ?? string.Empty;
        if (recordsPath.Length > 0 && recordsPath[0] != '/')
        {
            errors.Add(new ManifestError("RECORDS_PATH_INVALID", path + ".http.recordsPath", "recordsPath must be empty or an RFC 6901 JSON pointer starting with /."));
        }

        if (template.Length > 0)
        {
            var problem = PathTemplateRule.Check(template, out _);
            if (problem is not null)
            {
                errors.Add(new ManifestError("PATH_TEMPLATE_INVALID", path + ".http.path", problem));
            }
        }

        return (method, template, recordsPath);
    }

    /// <summary>Checks the declared parameters (C11, C13, C30) against the path template's placeholders.</summary>
    private static IReadOnlyList<ManifestParameter> CheckParameters(JsonElement operation, string path, string template, List<ManifestError> errors)
    {
        var list = new List<ManifestParameter>();
        if (!operation.TryGetProperty("parameters", out var parameters))
        {
            if (template.Length > 0 && PathTemplateRule.Check(template, out var placeholders0) is null && placeholders0.Count > 0)
            {
                errors.Add(new ManifestError("PATH_PLACEHOLDER_UNDECLARED", path + ".parameters", "Every path placeholder needs a declared in:path parameter."));
            }

            return list;
        }

        if (parameters.ValueKind != JsonValueKind.Array || parameters.GetArrayLength() > ConnectorLimits.MaxSchemaProperties)
        {
            errors.Add(new ManifestError("PARAMETERS_INVALID", path + ".parameters", "parameters must be an array of at most 100 entries."));
            return list;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var p in parameters.EnumerateArray())
        {
            var pp = $"{path}.parameters[{i++}]";
            if (p.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new ManifestError("PARAMETER_INVALID", pp, "A parameter must be an object."));
                continue;
            }

            CheckKeys(p, pp, new[] { "name", "in", "type", "required", "description", "enum", "maxLength", "pattern" }, errors);
            var name = ReadString(p, "name", pp, 64, true, errors) ?? string.Empty;
            if (name.Length > 0 && !NamePattern.IsMatch(name))
            {
                errors.Add(new ManifestError("PARAMETER_NAME_INVALID", pp + ".name", "A parameter name must match ^[A-Za-z_][A-Za-z0-9_]{0,63}$."));
            }

            if (name.Length > 0 && !names.Add(name))
            {
                errors.Add(new ManifestError("PARAMETER_DUPLICATE", pp + ".name", "Parameter names must be unique within an operation."));
            }

            var where = ReadString(p, "in", pp, 10, true, errors) ?? string.Empty;
            if (where.Length > 0 && where is not ("path" or "query"))
            {
                errors.Add(new ManifestError("PARAMETER_LOCATION_NOT_ALLOWED", pp + ".in", "A parameter can be placed in the path or the query only; header and body are not allowed."));
            }

            var type = ReadString(p, "type", pp, 16, false, errors) ?? "string";
            if (!ParameterTypes.Contains(type, StringComparer.Ordinal))
            {
                errors.Add(new ManifestError("PARAMETER_TYPE_INVALID", pp + ".type", "type must be string, integer, number or boolean."));
            }

            var required = p.TryGetProperty("required", out var req) && req.ValueKind == JsonValueKind.True;
            if (p.TryGetProperty("required", out var req2) && req2.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                errors.Add(new ManifestError("PARAMETER_INVALID", pp + ".required", "required must be true or false."));
            }

            if (where == "path" && !required)
            {
                errors.Add(new ManifestError("PATH_PARAMETER_NOT_REQUIRED", pp + ".required", "A path parameter must be required."));
            }

            var description = ReadString(p, "description", pp, ConnectorLimits.MaxDescription, false, errors);
            int? maxLength = null;
            if (p.TryGetProperty("maxLength", out var ml))
            {
                if (ml.ValueKind == JsonValueKind.Number && ml.TryGetInt32(out var mlv) && mlv is >= 1 and <= ConnectorLimits.MaxParameterLength)
                {
                    maxLength = mlv;
                }
                else
                {
                    errors.Add(new ManifestError("PARAMETER_LIMIT_INVALID", pp + ".maxLength", "maxLength must be a whole number from 1 to 1,024."));
                }
            }

            var pattern = ReadString(p, "pattern", pp, ConnectorLimits.MaxPattern, false, errors);
            if (pattern is not null && !SchemaRules.IsSafePattern(pattern))
            {
                errors.Add(new ManifestError("PATTERN_INVALID", pp + ".pattern", "pattern is not a valid regular expression (it is compiled non-backtracking, so some constructs are refused)."));
            }

            IReadOnlyList<string>? enumValues = null;
            if (p.TryGetProperty("enum", out var en))
            {
                if (en.ValueKind != JsonValueKind.Array || en.GetArrayLength() is 0 or > 200)
                {
                    errors.Add(new ManifestError("PARAMETER_ENUM_INVALID", pp + ".enum", "enum must be a non-empty array of at most 200 values."));
                }
                else
                {
                    enumValues = en.EnumerateArray().Select(e => e.GetRawText()).ToList();
                }
            }

            list.Add(new ManifestParameter(name, where, type, required, description, enumValues, maxLength, pattern));
        }

        if (template.Length > 0 && PathTemplateRule.Check(template, out var placeholders) is null)
        {
            var declaredPath = list.Where(x => x.In == "path").Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            if (placeholders.Any(ph => !declaredPath.Contains(ph)))
            {
                errors.Add(new ManifestError("PATH_PLACEHOLDER_UNDECLARED", path + ".http.path", "Every path placeholder must name a declared in:path parameter."));
            }

            if (declaredPath.Any(dp => !placeholders.Contains(dp)))
            {
                errors.Add(new ManifestError("PATH_PARAMETER_UNUSED", path + ".parameters", "Every in:path parameter must appear as a placeholder in the path."));
            }
        }

        return list;
    }

    /// <summary>Checks the optional paging block (C33).</summary>
    private static ManifestPaging? CheckPaging(JsonElement operation, string path, IReadOnlyList<ManifestParameter> parameters, List<ManifestError> errors)
    {
        if (!operation.TryGetProperty("paging", out var paging))
        {
            return null;
        }

        if (paging.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("PAGING_INVALID", path + ".paging", "paging must be an object."));
            return null;
        }

        CheckKeys(paging, path + ".paging", new[] { "type", "parameter", "nextPath" }, errors);
        var type = ReadString(paging, "type", path + ".paging", 10, true, errors) ?? string.Empty;
        if (type.Length > 0 && !PagingTypes.Contains(type, StringComparer.Ordinal))
        {
            errors.Add(new ManifestError("PAGING_INVALID", path + ".paging.type", "paging.type must be cursor, offset or link."));
        }

        var parameter = ReadString(paging, "parameter", path + ".paging", 64, false, errors);
        var nextPath = ReadString(paging, "nextPath", path + ".paging", 512, false, errors);
        if (type is "cursor" or "offset" && (parameter is null || !parameters.Any(p => p.In == "query" && p.Name == parameter)))
        {
            errors.Add(new ManifestError("PAGING_INVALID", path + ".paging.parameter", "cursor and offset paging name a declared query parameter."));
        }

        if (type == "cursor" && (nextPath is null || nextPath.Length == 0 || nextPath[0] != '/'))
        {
            errors.Add(new ManifestError("PAGING_INVALID", path + ".paging.nextPath", "cursor paging needs nextPath, a JSON pointer to the next cursor."));
        }

        return new ManifestPaging(type, parameter, nextPath);
    }

    /// <summary>Adds an UNKNOWN_PROPERTY error for every property not in the allow-list.</summary>
    private static void CheckKeys(JsonElement element, string path, string[] allowed, List<ManifestError> errors)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                errors.Add(new ManifestError("UNKNOWN_PROPERTY", $"{path}.{SecretLikeContent.MaskSegment(property.Name, false)}", "This property is not part of the manifest format."));
            }
        }
    }

    /// <summary>Reads a bounded text property; adds an error when it is required and missing, not text, empty or too long.</summary>
    private static string? ReadString(JsonElement element, string name, string path, int maxLength, bool required, List<ManifestError> errors)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            if (required)
            {
                errors.Add(new ManifestError("PROPERTY_REQUIRED", $"{path}.{name}", $"{name} is required."));
            }

            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add(new ManifestError("PROPERTY_INVALID", $"{path}.{name}", $"{name} must be text."));
            return null;
        }

        var text = value.GetString()!;
        if ((required && text.Length == 0) || text.Length > maxLength)
        {
            errors.Add(new ManifestError("PROPERTY_LENGTH", $"{path}.{name}", $"{name} must be 1 to {maxLength} characters."));
            return null;
        }

        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            errors.Add(new ManifestError("PROPERTY_INVALID", $"{path}.{name}", $"{name} must not contain control characters."));
            return null;
        }

        return text;
    }

    /// <summary>Reads an optional integer inside an object property (for example rateLimits.requestsPerMinute).</summary>
    private static int? ReadOptionalInt(JsonElement root, string objectName, string name, int min, int max, string code, List<ManifestError> errors, bool requireObject)
    {
        if (!root.TryGetProperty(objectName, out var container))
        {
            return null;
        }

        if (container.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ManifestError("PROPERTY_INVALID", $"$.{objectName}", $"{objectName} must be an object."));
            return null;
        }

        CheckKeys(container, $"$.{objectName}", new[] { name }, errors);
        return ReadOptionalIntTop(container, name, min, max, code, errors, $"$.{objectName}");
    }

    /// <summary>Reads an optional whole number within [min, max]; a value above the platform ceiling reports the code.</summary>
    private static int? ReadOptionalIntTop(JsonElement element, string name, int min, int max, string code, List<ManifestError> errors, string path = "$")
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min)
        {
            errors.Add(new ManifestError("PROPERTY_INVALID", $"{path}.{name}", $"{name} must be a whole number of at least {min}."));
            return null;
        }

        if (number > max)
        {
            errors.Add(new ManifestError(code, $"{path}.{name}", $"{name} cannot be above {max}."));
            return null;
        }

        return number;
    }

    /// <summary>Re-serialises an object without one top-level property.</summary>
    private static string RemoveProperty(JsonElement root, string name)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in root.EnumerateObject().Where(p => p.Name != name))
            {
                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
