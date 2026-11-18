// File: ConnectorImporter.cs
// IConnectorImporter: turns an OpenAPI 3 document (JSON or YAML) or a Postman collection v2.1 into a DRAFT manifest for review
// (build-connector-framework, D12; controls C14 and C15). It is offline by construction: it receives text only, resolves $ref only to
// #/components/... inside the same document with cycle detection and an expansion budget of 10,000 resolutions, refuses any external
// reference anywhere in the file, and never fetches anything. It keeps only GET and HEAD operations (everything else is listed as skipped),
// re-derives every path and passes it through the same path-template rule the validator uses, and drops what must not be stored:
// servers and hosts (a connection hint only), auth values (type only), examples and sample responses, and Postman scripts (never evaluated).
// The shared validator still runs on the result before anything is saved.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentToolkit.Infrastructure.Import;

/// <summary>Offline OpenAPI and Postman parsers.</summary>
public sealed class ConnectorImporter : IConnectorImporter
{
    private const int RefBudget = 10_000;
    private const int MaxOperations = 200;
    private const int MaxSkippedListed = 1000; // a very wide document must not return a skipped list of tens of thousands of entries (Q9)
    private static readonly string[] OpenApiMethods = { "get", "put", "post", "delete", "options", "head", "patch", "trace" };
    private static readonly Regex ParameterName = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex HeaderName = new("^[A-Za-z0-9-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read JSON or YAML with the bounded reader (aliases, tags, depth and node limits). The root must be an OpenAPI 3.x object.
    /// 2. Refuse any $ref that is not a #/ fragment, anywhere in the file, and any alias chain in components that loops.
    /// 3. Take the first server URL as a hint and the first security scheme's type as the auth hint (values dropped).
    /// 4. For each path and each of GET and HEAD, build an operation (parameters, key, description, records pointer); other methods are skipped.
    /// 5. Write the draft manifest.
    /// </remarks>
    public ImportConversion FromOpenApi(string content)
    {
        var root = SafeYamlReader.Read(content) as JsonObject ?? throw new ImportRefusedException("IMPORT_NOT_OPENAPI3", "The file is not an OpenAPI 3 document.");
        if (!(root["openapi"] is JsonValue version && version.TryGetValue<string>(out var versionText) && versionText.StartsWith("3.", StringComparison.Ordinal)))
        {
            throw new ImportRefusedException("IMPORT_NOT_OPENAPI3", "The file is not an OpenAPI 3 document (only 3.x is supported).");
        }

        CheckRefs(root, "#", 0);
        var budget = new RefBudgetCounter();
        CheckAliasCycles(root, budget);

        var warnings = new List<string>();
        var skipped = new List<(string, string)>();
        var title = Text(root["info"]?["title"], 200);
        var server = (root["servers"] as JsonArray)?.FirstOrDefault()?["url"] is JsonValue sv && sv.TryGetValue<string>(out var serverText) ? SafeHint(serverText) : null;
        var (authType, placement) = OpenApiAuth(root, budget);

        var operations = new List<OperationDraft>();
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        if (root["paths"] is JsonObject paths)
        {
            foreach (var (template, pathItemNode) in paths)
            {
                if (pathItemNode is not JsonObject pathItem)
                {
                    continue;
                }

                foreach (var method in OpenApiMethods)
                {
                    if (pathItem[method] is not JsonObject operation)
                    {
                        continue;
                    }

                    var label = $"{method.ToUpperInvariant()} {Clip(template, 80)}";
                    if (method is not ("get" or "head"))
                    {
                        skipped.Add((label, "Only GET and HEAD are supported; write operations are not imported."));
                        continue;
                    }

                    if (operations.Count >= MaxOperations)
                    {
                        if (skipped.Count < MaxSkippedListed)
                    {
                        skipped.Add((label, "Too many operations; only the first 200 are imported."));
                    }
                        continue;
                    }

                    try
                    {
                        operations.Add(OpenApiOperation(root, pathItem, operation, template, method, label, usedKeys, budget, warnings));
                    }
                    catch (SkipOperation skip)
                    {
                        skipped.Add((label, skip.Message));
                    }
                }
            }
        }

        return new ImportConversion(WriteManifest(title, authType, placement, operations), title, server, authType, skipped, warnings.Distinct().ToList());
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read JSON (depth 64). info.schema must name Postman collection v2.1.
    /// 2. Walk items (folders recursively, depth 16, at most 5,000 items). Only GET and HEAD requests are kept; others are skipped.
    /// 3. Re-derive the path from the url (a :name or whole-segment {{name}} becomes a {name} placeholder); the host and {{baseUrl}} become a hint only.
    /// 4. Query keys become declared query parameters; every value, header, body, script (event), auth value and saved response is dropped.
    /// 5. Write the draft manifest.
    /// </remarks>
    public ImportConversion FromPostman(string content)
    {
        var root = SafeYamlReader.Read(content) as JsonObject ?? throw new ImportRefusedException("IMPORT_NOT_POSTMAN", "The file is not a Postman collection.");
        var schema = Text(root["info"]?["schema"], 300);
        if (!schema.Contains("collection/v2.1", StringComparison.Ordinal))
        {
            throw new ImportRefusedException("IMPORT_NOT_POSTMAN_V21", "Only Postman collection v2.1 is supported.");
        }

        var warnings = new List<string>();
        var skipped = new List<(string, string)>();
        var operations = new List<OperationDraft>();
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        var title = Text(root["info"]?["name"], 200);
        string? hint = null;
        if (root["variable"] is JsonArray variables)
        {
            foreach (var variable in variables.OfType<JsonObject>())
            {
                if (Text(variable["key"], 64) == "baseUrl" && SafeHint(Text(variable["value"], 2048)) is { } baseUrl)
                {
                    hint = baseUrl;
                }
            }
        }

        var (authType, placement) = PostmanAuth(root["auth"] as JsonObject);
        var visited = 0;
        if (root["event"] is JsonArray)
        {
            warnings.Add("Collection scripts were not imported.");
        }

        WalkItems(root["item"] as JsonArray, 1, ref visited, operations, skipped, warnings, usedKeys, ref hint, ref authType, ref placement);
        return new ImportConversion(WriteManifest(title, authType, placement, operations), title, hint, authType, skipped, warnings.Distinct().ToList());
    }

    /// <summary>Walks Postman items depth-first, keeping GET and HEAD requests.</summary>
    private void WalkItems(
        JsonArray? items, int depth, ref int visited, List<OperationDraft> operations, List<(string, string)> skipped, List<string> warnings,
        HashSet<string> usedKeys, ref string? hint, ref string? authType, ref (string In, string Name)? placement)
    {
        if (items is null)
        {
            return;
        }

        if (depth > 16)
        {
            throw new ImportRefusedException("IMPORT_TOO_COMPLEX", "The collection is nested too deeply.");
        }

        foreach (var node in items.OfType<JsonObject>())
        {
            if (++visited > 5000)
            {
                throw new ImportRefusedException("IMPORT_TOO_COMPLEX", "The collection has too many items.");
            }

            if (node["event"] is JsonArray)
            {
                warnings.Add("Request scripts were not imported.");
            }

            if (node["response"] is JsonArray { Count: > 0 })
            {
                warnings.Add("Saved example responses were not imported.");
            }

            if (node["item"] is JsonArray children)
            {
                WalkItems(children, depth + 1, ref visited, operations, skipped, warnings, usedKeys, ref hint, ref authType, ref placement);
                continue;
            }

            if (node["request"] is not JsonObject request)
            {
                continue;
            }

            var name = Text(node["name"], 200);
            var method = (request["method"] is JsonValue m && m.TryGetValue<string>(out var methodText) ? methodText : "GET").Trim().ToUpperInvariant();
            var url = request["url"];
            var label = $"{method} {Clip(name, 80)}";
            if (method is not ("GET" or "HEAD"))
            {
                skipped.Add((label, "Only GET and HEAD are supported; write operations are not imported."));
                continue;
            }

            if (operations.Count >= MaxOperations)
            {
                if (skipped.Count < MaxSkippedListed)
                    {
                        skipped.Add((label, "Too many operations; only the first 200 are imported."));
                    }
                continue;
            }

            try
            {
                var (segments, queryNames, serverHint) = PostmanUrl(url);
                hint ??= serverHint;
                var parameters = new List<ParameterDraft>();
                var template = new StringBuilder();
                foreach (var segment in segments)
                {
                    template.Append('/');
                    if (segment.StartsWith(':') && ParameterName.IsMatch(segment[1..]))
                    {
                        AddPathParameter(parameters, segment[1..]);
                        template.Append('{').Append(segment[1..]).Append('}');
                    }
                    else if (segment.StartsWith("{{", StringComparison.Ordinal) && segment.EndsWith("}}", StringComparison.Ordinal) && ParameterName.IsMatch(segment[2..^2]))
                    {
                        AddPathParameter(parameters, segment[2..^2]);
                        template.Append('{').Append(segment[2..^2]).Append('}');
                    }
                    else
                    {
                        template.Append(segment);
                    }
                }

                var path = template.Length == 0 ? "/" : template.ToString();
                if (PathTemplateRule.Check(path, out _) is not null)
                {
                    throw new SkipOperation("The request path is not a safe path template.");
                }

                foreach (var q in queryNames.Where(q => ParameterName.IsMatch(q)).Distinct())
                {
                    parameters.Add(new ParameterDraft(q, "query", "string", false, null, null, null));
                }

                var description = request["description"] is JsonValue d && d.TryGetValue<string>(out var dt) ? dt
                    : Text(request["description"]?["content"], 2000);
                operations.Add(new OperationDraft(UniqueKey(Slug(name, method + "_" + path), usedKeys), Clip(name, 200).Length == 0 ? "Request" : Clip(name, 200), "General", Clip(description, 2000), method, path, string.Empty, parameters));
                if (request["auth"] is JsonObject requestAuth && authType is null)
                {
                    (authType, placement) = PostmanAuth(requestAuth);
                }
            }
            catch (SkipOperation skip)
            {
                skipped.Add((label, skip.Message));
            }
        }
    }

    /// <summary>Extracts path segments, query names and a server hint from a Postman url (string or object).</summary>
    private static (List<string> Segments, List<string> QueryNames, string? ServerHint) PostmanUrl(JsonNode? url)
    {
        var segments = new List<string>();
        var query = new List<string>();
        string? hint = null;
        if (url is JsonValue raw && raw.TryGetValue<string>(out var rawText))
        {
            var text = rawText.Split('#')[0];
            var queryIndex = text.IndexOf('?');
            if (queryIndex >= 0)
            {
                query.AddRange(text[(queryIndex + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')[0]));
                text = text[..queryIndex];
            }

            if (text.StartsWith("{{", StringComparison.Ordinal))
            {
                var close = text.IndexOf("}}", StringComparison.Ordinal);
                text = close < 0 ? string.Empty : text[(close + 2)..];
            }
            else if (text.Contains("://", StringComparison.Ordinal))
            {
                var afterScheme = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..];
                var slash = afterScheme.IndexOf('/');
                hint = SafeHint(text[..(text.IndexOf("://", StringComparison.Ordinal) + 3 + (slash < 0 ? afterScheme.Length : slash))]);
                text = slash < 0 ? string.Empty : afterScheme[slash..];
            }

            segments.AddRange(text.Split('/', StringSplitOptions.RemoveEmptyEntries));
            return (segments, query, hint);
        }

        if (url is JsonObject obj)
        {
            if (obj["path"] is JsonArray path)
            {
                foreach (var part in path)
                {
                    var value = part is JsonValue v && v.TryGetValue<string>(out var s) ? s : Text(part?["value"], 256);
                    if (value.Length > 0)
                    {
                        segments.Add(value);
                    }
                }
            }
            else if (obj["path"] is JsonValue pathText && pathText.TryGetValue<string>(out var pt))
            {
                segments.AddRange(pt.Split('/', StringSplitOptions.RemoveEmptyEntries));
            }

            if (obj["query"] is JsonArray q)
            {
                query.AddRange(q.OfType<JsonObject>().Where(x => x["disabled"]?.GetValue<bool>() != true).Select(x => Text(x["key"], 64)).Where(k => k.Length > 0));
            }

            if (obj["host"] is JsonArray host && host.Count > 0 && !(host[0]?.GetValue<string>() ?? string.Empty).StartsWith("{{", StringComparison.Ordinal))
            {
                hint = SafeHint(Text(obj["protocol"], 10).Length > 0
                    ? Text(obj["protocol"], 10) + "://" + string.Join('.', host.Select(h => h?.GetValue<string>() ?? string.Empty))
                    : "https://" + string.Join('.', host.Select(h => h?.GetValue<string>() ?? string.Empty)));
            }

            return (segments, query, hint);
        }

        throw new SkipOperation("The request has no usable url.");
    }

    /// <summary>Adds a required string path parameter once.</summary>
    private static void AddPathParameter(List<ParameterDraft> parameters, string name)
    {
        if (!parameters.Any(p => p.Name == name))
        {
            parameters.Add(new ParameterDraft(name, "path", "string", true, null, null, null));
        }
    }

    /// <summary>Reads the auth scheme type of a Postman auth object (values dropped); only the apikey header or query NAME is kept.</summary>
    private static (string? Type, (string In, string Name)? Placement) PostmanAuth(JsonObject? auth)
    {
        if (auth is null)
        {
            return (null, null);
        }

        var type = Text(auth["type"], 30);
        switch (type)
        {
            case "bearer":
                return ("bearer", null);
            case "basic":
                return ("basic", null);
            case "oauth2":
                return ("oauth2ClientCredentials", null);
            case "apikey":
                string? name = null;
                var where = "header";
                if (auth["apikey"] is JsonArray entries)
                {
                    foreach (var entry in entries.OfType<JsonObject>())
                    {
                        var key = Text(entry["key"], 20);
                        if (key == "key")
                        {
                            name = Text(entry["value"], 64);
                        }
                        else if (key == "in")
                        {
                            where = Text(entry["value"], 10) == "query" ? "query" : "header";
                        }
                    }
                }

                return name is not null && HeaderName.IsMatch(name) ? ("apiKey", (where, name)) : (null, null);
            default:
                return (null, null);
        }
    }

    /// <summary>Reads the first security scheme of an OpenAPI document as a type (and an apiKey placement NAME); values never exist in OpenAPI schemes.</summary>
    private static (string? Type, (string In, string Name)? Placement) OpenApiAuth(JsonObject root, RefBudgetCounter budget)
    {
        if (root["components"]?["securitySchemes"] is not JsonObject schemes)
        {
            return (null, null);
        }

        foreach (var (_, schemeNode) in schemes)
        {
            if (Resolve(root, schemeNode, budget) is not JsonObject scheme)
            {
                continue;
            }

            var type = Text(scheme["type"], 30);
            if (type == "http")
            {
                var kind = Text(scheme["scheme"], 20).ToLowerInvariant();
                return kind == "bearer" ? ("bearer", null) : kind == "basic" ? ("basic", null) : (null, null);
            }

            if (type == "oauth2")
            {
                return ("oauth2ClientCredentials", null);
            }

            if (type == "apiKey")
            {
                var name = Text(scheme["name"], 64);
                var where = Text(scheme["in"], 10);
                return where is "header" or "query" && HeaderName.IsMatch(name) ? ("apiKey", (where, name)) : (null, null);
            }
        }

        return (null, null);
    }

    /// <summary>Builds one operation draft from an OpenAPI operation (GET or HEAD).</summary>
    private OperationDraft OpenApiOperation(
        JsonObject root, JsonObject pathItem, JsonObject operation, string template, string method, string label, HashSet<string> usedKeys, RefBudgetCounter budget, List<string> warnings)
    {
        if (PathTemplateRule.Check(template, out var placeholders) is not null)
        {
            throw new SkipOperation("The path is not a safe path template.");
        }

        var parameters = new List<ParameterDraft>();
        foreach (var source in new[] { pathItem["parameters"], operation["parameters"] })
        {
            if (source is not JsonArray array)
            {
                continue;
            }

            foreach (var item in array)
            {
                if (Resolve(root, item, budget) is not JsonObject parameter)
                {
                    continue;
                }

                var where = Text(parameter["in"], 10);
                var name = Text(parameter["name"], 64);
                if (where is not ("path" or "query"))
                {
                    warnings.Add("Header and cookie parameters were not imported.");
                    continue;
                }

                if (!ParameterName.IsMatch(name))
                {
                    if (where == "path")
                    {
                        throw new SkipOperation("A path parameter name is not supported.");
                    }

                    warnings.Add("Parameters with unsupported names were not imported.");
                    continue;
                }

                var schemaNode = Resolve(root, parameter["schema"], budget) as JsonObject;
                var type = Text(schemaNode?["type"], 20);
                var kept = type is "string" or "integer" or "number" or "boolean" ? type : "string";
                string[]? enumValues = schemaNode?["enum"] is JsonArray ev && ev.Count is > 0 and <= 200 && ev.All(e => e is JsonValue) ? ev.Select(e => e!.ToJsonString()).ToArray() : null;
                int? maxLength = schemaNode?["maxLength"] is JsonValue ml && ml.TryGetValue<int>(out var mlv) && mlv is >= 1 and <= 1024 ? mlv : null;
                var pattern = Text(schemaNode?["pattern"], 512);
                parameters.RemoveAll(p => p.Name == name);
                parameters.Add(new ParameterDraft(
                    name, where, kept, where == "path" || parameter["required"]?.GetValue<bool>() == true,
                    Clip(Text(parameter["description"], 2000), 2000).Length == 0 ? null : Clip(Text(parameter["description"], 2000), 2000), enumValues, maxLength,
                    pattern.Length > 0 && SchemaRules.IsSafePattern(pattern) ? pattern : null));
            }
        }

        foreach (var placeholder in placeholders.Where(ph => !parameters.Any(p => p.Name == ph && p.In == "path")))
        {
            AddPathParameter(parameters, placeholder);
        }

        parameters.RemoveAll(p => p.In == "path" && !placeholders.Contains(p.Name));

        var summary = Text(operation["summary"], 200);
        var description = Text(operation["description"], 2000);
        var key = UniqueKey(Slug(Text(operation["operationId"], 64), method + "_" + template), usedKeys);
        var category = operation["tags"] is JsonArray { Count: > 0 } tags ? Clip(Text(tags[0], 100), 100) : string.Empty;
        return new OperationDraft(
            key, summary.Length > 0 ? summary : key, category.Length > 0 ? category : "General", description.Length > 0 ? description : summary,
            method.ToUpperInvariant(), template, RecordsPointer(root, operation, budget), parameters);
    }

    /// <summary>Guesses the records pointer from the 200 response schema: an array root, or the first array property among well-known names.</summary>
    private static string RecordsPointer(JsonObject root, JsonObject operation, RefBudgetCounter budget)
    {
        var schema = Resolve(root, Resolve(root, operation["responses"]?["200"], budget)?["content"]?["application/json"]?["schema"], budget) as JsonObject;
        if (schema is null)
        {
            return string.Empty;
        }

        if (Text(schema["type"], 10) == "array")
        {
            return string.Empty;
        }

        if (schema["properties"] is JsonObject props)
        {
            foreach (var candidate in new[] { "items", "data", "results", "records", "value" })
            {
                if (props[candidate] is { } property && Text(Resolve(root, property, budget)?["type"], 10) == "array")
                {
                    return "/" + candidate;
                }
            }
        }

        return string.Empty;
    }

    /// <summary>Resolves a $ref to #/components/... within the document, counting the budget and detecting loops; non-refs pass through.</summary>
    private static JsonNode? Resolve(JsonObject root, JsonNode? node, RefBudgetCounter budget)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (node is JsonObject obj && obj["$ref"] is JsonValue reference && reference.TryGetValue<string>(out var path))
        {
            if (++budget.Count > RefBudget)
            {
                throw new ImportRefusedException("IMPORT_REF_BUDGET", "The file uses too many references.");
            }

            if (!path.StartsWith("#/components/", StringComparison.Ordinal))
            {
                throw new ImportRefusedException("IMPORT_EXTERNAL_REF", "Only references inside #/components are supported; external references are refused.");
            }

            if (!seen.Add(path))
            {
                throw new ImportRefusedException("IMPORT_REF_CYCLE", "The file has a reference cycle.");
            }

            JsonNode? target = root;
            foreach (var part in path[2..].Split('/'))
            {
                target = (target as JsonObject)?[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
            }

            node = target;
        }

        return node;
    }

    /// <summary>Refuses a $ref that is not a #/ fragment anywhere in the document (nothing external is ever followed).</summary>
    private static void CheckRefs(JsonNode? node, string path, int depth)
    {
        if (depth > 70)
        {
            throw new ImportRefusedException("IMPORT_TOO_COMPLEX", "The file is nested too deeply.");
        }

        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    if (key == "$ref" && value is JsonValue v && v.TryGetValue<string>(out var reference) && !reference.StartsWith("#/", StringComparison.Ordinal))
                    {
                        throw new ImportRefusedException("IMPORT_EXTERNAL_REF", "External references are refused; the import never fetches anything.");
                    }

                    CheckRefs(value, path, depth + 1);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    CheckRefs(item, path, depth + 1);
                }

                break;
        }
    }

    /// <summary>Walks every component that is a pure $ref alias and refuses a chain that loops.</summary>
    private static void CheckAliasCycles(JsonObject root, RefBudgetCounter budget)
    {
        if (root["components"] is not JsonObject components)
        {
            return;
        }

        foreach (var (_, group) in components)
        {
            if (group is not JsonObject entries)
            {
                continue;
            }

            foreach (var (_, entry) in entries)
            {
                if (entry is JsonObject { Count: 1 } alias && alias["$ref"] is not null)
                {
                    Resolve(root, entry, budget);
                }
            }
        }
    }

    /// <summary>Writes the draft manifest JSON the shared validator then checks.</summary>
    private static string WriteManifest(string title, string? authType, (string In, string Name)? placement, List<OperationDraft> operations)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("manifestVersion", 1);
            writer.WriteString("engine", "HttpApi");
            writer.WriteString("provider", "generic");
            writer.WriteString("version", "1.0.0");
            writer.WriteStartObject("display");
            writer.WriteString("name", string.IsNullOrWhiteSpace(title) ? "Imported API" : Clip(title, 200));
            writer.WriteString("description", string.Empty);
            writer.WriteString("iconKey", "http");
            writer.WriteEndObject();
            writer.WriteStartObject("auth");
            writer.WriteString("type", authType ?? "none");
            if (authType == "apiKey" && placement is { } p)
            {
                writer.WriteStartObject("placement");
                writer.WriteString("in", p.In);
                writer.WriteString("name", p.Name);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteStartArray("operations");
            foreach (var op in operations)
            {
                writer.WriteStartObject();
                writer.WriteString("key", op.Key);
                writer.WriteString("displayName", op.DisplayName);
                writer.WriteString("category", op.Category);
                writer.WriteString("description", op.Description);
                writer.WriteStartObject("http");
                writer.WriteString("method", op.Method);
                writer.WriteString("path", op.Path);
                writer.WriteString("recordsPath", op.RecordsPath);
                writer.WriteEndObject();
                writer.WriteStartArray("parameters");
                foreach (var parameter in op.Parameters)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", parameter.Name);
                    writer.WriteString("in", parameter.In);
                    writer.WriteString("type", parameter.Type);
                    writer.WriteBoolean("required", parameter.Required);
                    if (parameter.Description is not null)
                    {
                        writer.WriteString("description", parameter.Description);
                    }

                    if (parameter.Enum is not null)
                    {
                        writer.WriteStartArray("enum");
                        foreach (var raw in parameter.Enum)
                        {
                            using var token = JsonDocument.Parse(raw);
                            token.RootElement.WriteTo(writer);
                        }

                        writer.WriteEndArray();
                    }

                    if (parameter.MaxLength is { } ml)
                    {
                        writer.WriteNumber("maxLength", ml);
                    }

                    if (parameter.Pattern is not null)
                    {
                        writer.WriteString("pattern", parameter.Pattern);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>A short operation key from an id or fallback text: lower-case letters, digits and underscores, starting with a letter.</summary>
    private static string Slug(string preferred, string fallback)
    {
        var text = preferred.Length > 0 ? preferred : fallback;
        var spaced = Regex.Replace(text, "(?<=[a-z0-9])(?=[A-Z])", "_", RegexOptions.None, TimeSpan.FromSeconds(1));
        var slug = Regex.Replace(spaced.ToLowerInvariant(), "[^a-z0-9]+", "_", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim('_');
        if (slug.Length == 0 || !char.IsAsciiLetterLower(slug[0]))
        {
            slug = "op_" + slug;
        }

        return slug.Length > 60 ? slug[..60].TrimEnd('_') : slug;
    }

    /// <summary>Makes a key unique within one import by appending _2, _3 and so on.</summary>
    private static string UniqueKey(string key, HashSet<string> used)
    {
        var candidate = key;
        for (var n = 2; !used.Add(candidate); n++)
        {
            candidate = key + "_" + n;
        }

        return candidate;
    }

    /// <summary>Reads a string node, clipped to a maximum length; non-strings give an empty string.</summary>
    private static string Text(JsonNode? node, int max) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? Clip(text, max) : string.Empty;

    /// <summary>Clips text to a maximum length.</summary>
    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>Turns a server or base URL into a display hint: absolute http(s) only, no userinfo, query or fragment; otherwise null.</summary>
    private static string? SafeHint(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.UserInfo.Length > 0)
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Path);
    }

    /// <summary>A running total of resolved references (the 10,000-node expansion budget).</summary>
    private sealed class RefBudgetCounter
    {
        /// <summary>References resolved so far.</summary>
        public int Count { get; set; }
    }

    /// <summary>Thrown to skip one operation with a fixed reason.</summary>
    private sealed class SkipOperation : Exception
    {
        /// <summary>Creates the exception.</summary>
        /// <param name="message">The fixed reason shown in the skipped list.</param>
        public SkipOperation(string message) : base(message) { }
    }

    /// <summary>An operation before it is written.</summary>
    private sealed record OperationDraft(string Key, string DisplayName, string Category, string Description, string Method, string Path, string RecordsPath, List<ParameterDraft> Parameters);

    /// <summary>A parameter before it is written.</summary>
    private sealed record ParameterDraft(string Name, string In, string Type, bool Required, string? Description, string[]? Enum, int? MaxLength, string? Pattern = null);
}
