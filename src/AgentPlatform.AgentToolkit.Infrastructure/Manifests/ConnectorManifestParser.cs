// File: ConnectorManifestParser.cs
// The validating parser that turns a connector manifest (JSON text) into a ConnectorDefinition. Operations and their
// input and output schemas are DATA: they come from a manifest, never from C# constants (ADR 0001 section 2.3). The parser is
// strict on purpose, because a manifest is what the catalog (and so every tool author and every promotion gate) will trust:
//   * unknown properties are errors (a typo must not silently drop a field);
//   * every operation key matches ^[a-z0-9_]+$ and is unique;
//   * sideEffect, risk, status and every platform feature are exact enum names;
//   * input and output schemas are JSON objects that pass a structural JSON Schema check (known "type" names, "properties"
//     an object of schemas, "required" an array of strings, "enum" a non-empty array, bounded size and depth). Keywords this
//     check does not know, including "x-" extension keywords such as x-operationConfigSchema, pass through untouched.
// All problems are collected and reported together, naming the manifest, so one run shows every fix needed.

using System.Text.Json;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Infrastructure.Manifests;

/// <summary>Parses and validates connector manifests.</summary>
public static class ConnectorManifestParser
{
    /// <summary>The manifest format version this parser understands.</summary>
    public const int SupportedManifestVersion = 1;

    /// <summary>The longest schema text accepted for one schema.</summary>
    public const int MaxSchemaLength = 64 * 1024;

    private const int MaxSchemaDepth = 24;

    private static readonly HashSet<string> ManifestProperties = new(StringComparer.Ordinal)
    {
        "manifestVersion", "connectorType", "displayName", "version", "engineType", "platformFeatures", "operations"
    };

    private static readonly HashSet<string> OperationProperties = new(StringComparer.Ordinal)
    {
        "key", "displayName", "category", "description", "sideEffect", "risk", "credentialScopeHint", "status",
        "minConnectorVersion", "sortOrder", "inputSchema", "outputSchema", "internal"
    };

    private static readonly HashSet<string> SchemaTypeNames = new(StringComparer.Ordinal)
    {
        "object", "array", "string", "number", "integer", "boolean", "null"
    };

    /// <summary>Parses one manifest into a definition.</summary>
    /// <param name="json">The manifest text.</param>
    /// <param name="manifestName">The manifest's name (the resource name), used in error messages.</param>
    /// <returns>The validated definition, with its operations.</returns>
    /// <exception cref="ConnectorManifestException">Thrown when the text is not valid JSON or any rule is broken; Errors lists every problem.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Parse the text (a syntax error is reported with its position) and require a JSON object at the top.
    /// 2. Reject unknown top-level properties, check manifestVersion, and read the connector identity and the platform features.
    /// 3. For each operation, reject unknown properties, read and bound its text fields, parse the enums exactly, and validate
    ///    both schemas structurally; store each schema as compact JSON.
    /// 4. If any problem was recorded, throw once with all of them; otherwise build the definition (whose constructor re-checks
    ///    the key format and uniqueness).
    /// </remarks>
    public static ConnectorDefinition Parse(string json, string manifestName)
    {
        var errors = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new ConnectorManifestException(manifestName, new[] { $"Not valid JSON: {ex.Message}" });
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ConnectorManifestException(manifestName, new[] { "The manifest must be a JSON object." });
            }

            foreach (var property in root.EnumerateObject().Where(p => !ManifestProperties.Contains(p.Name)))
            {
                errors.Add($"Unknown manifest property '{property.Name}'.");
            }

            if (!root.TryGetProperty("manifestVersion", out var versionElement) || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var manifestVersion) || manifestVersion != SupportedManifestVersion)
            {
                errors.Add($"manifestVersion must be {SupportedManifestVersion}.");
            }

            var connectorType = ReadText(root, "connectorType", 100, required: true, errors, "manifest");
            if (connectorType is not null && !IsValidConnectorType(connectorType))
            {
                errors.Add("connectorType may contain only letters, digits, '.', '_' and '-', and must start with a letter or digit.");
            }

            var displayName = ReadText(root, "displayName", 200, required: true, errors, "manifest");
            var version = ReadText(root, "version", 50, required: true, errors, "manifest");
            var engineType = ReadText(root, "engineType", 50, required: true, errors, "manifest");

            var features = new List<ConnectorCapabilityKind>();
            if (root.TryGetProperty("platformFeatures", out var featuresElement))
            {
                if (featuresElement.ValueKind != JsonValueKind.Array)
                {
                    errors.Add("platformFeatures must be an array.");
                }
                else
                {
                    foreach (var feature in featuresElement.EnumerateArray())
                    {
                        if (!TryParseExact<ConnectorCapabilityKind>(feature, out var kind))
                        {
                            errors.Add($"Unknown platform feature '{feature}'. Allowed: {string.Join(", ", Enum.GetNames<ConnectorCapabilityKind>())}.");
                        }
                        else
                        {
                            features.Add(kind);
                        }
                    }
                }
            }

            var operations = new List<ConnectorOperation>();
            if (!root.TryGetProperty("operations", out var operationsElement) || operationsElement.ValueKind != JsonValueKind.Array)
            {
                errors.Add("operations must be an array.");
            }
            else
            {
                var index = 0;
                foreach (var element in operationsElement.EnumerateArray())
                {
                    index++;
                    var operation = ParseOperation(element, connectorType ?? string.Empty, index, errors);
                    if (operation is not null)
                    {
                        operations.Add(operation);
                    }
                }
            }

            if (errors.Count == 0)
            {
                try
                {
                    return new ConnectorDefinition(connectorType!, displayName!, version!, features, engineType, operations);
                }
                catch (ArgumentException ex)
                {
                    errors.Add(ex.Message);
                }
            }

            throw new ConnectorManifestException(manifestName, errors);
        }
    }

    /// <summary>Parses one operation object; records problems and returns null when it cannot be built.</summary>
    /// <param name="element">The operation JSON object.</param>
    /// <param name="connectorType">The owning connector type.</param>
    /// <param name="index">The 1-based position, for messages.</param>
    /// <param name="errors">Where problems are recorded.</param>
    /// <returns>The operation, or null when a problem was recorded.</returns>
    private static ConnectorOperation? ParseOperation(JsonElement element, string connectorType, int index, List<string> errors)
    {
        var before = errors.Count;
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"Operation #{index} must be an object.");
            return null;
        }

        var label = $"operation #{index}";
        foreach (var property in element.EnumerateObject().Where(p => !OperationProperties.Contains(p.Name)))
        {
            errors.Add($"Unknown property '{property.Name}' in {label}.");
        }

        var key = ReadText(element, "key", 100, required: true, errors, label);
        if (key is not null)
        {
            label = $"operation '{key}'";
            if (!ConnectorDefinition.IsValidOperationKey(key))
            {
                errors.Add($"The key of {label} must match ^[a-z0-9_]+$ (at most 100 characters).");
            }
        }

        var displayName = ReadText(element, "displayName", 200, required: true, errors, label);
        var category = ReadText(element, "category", 100, required: true, errors, label);
        var description = ReadText(element, "description", 2000, required: true, errors, label);
        var hint = ReadText(element, "credentialScopeHint", 200, required: false, errors, label);
        var minVersion = ReadText(element, "minConnectorVersion", 50, required: true, errors, label);
        var sideEffect = ReadEnum<ConnectorOperationSideEffect>(element, "sideEffect", errors, label);
        var risk = ReadEnum<ConnectorOperationRisk>(element, "risk", errors, label);
        var status = ReadEnum<ConnectorOperationStatus>(element, "status", errors, label);

        var sortOrder = 0;
        if (element.TryGetProperty("sortOrder", out var sortElement) && (sortElement.ValueKind != JsonValueKind.Number || !sortElement.TryGetInt32(out sortOrder)))
        {
            errors.Add($"sortOrder of {label} must be an integer.");
        }

        var isInternal = false;
        if (element.TryGetProperty("internal", out var internalElement))
        {
            if (internalElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                isInternal = internalElement.GetBoolean();
            }
            else
            {
                errors.Add($"internal of {label} must be true or false.");
            }
        }

        var input = ReadSchema(element, "inputSchema", errors, label);
        var output = ReadSchema(element, "outputSchema", errors, label);

        if (errors.Count > before || key is null || displayName is null || category is null || description is null
            || minVersion is null || sideEffect is null || risk is null || status is null || input is null || output is null)
        {
            return null;
        }

        return new ConnectorOperation(
            connectorType, key, displayName, category, description, input, output,
            sideEffect.Value, hint, risk.Value, status.Value, minVersion, sortOrder, isInternal);
    }

    /// <summary>Reads a bounded, trimmed string property.</summary>
    /// <param name="parent">The object holding the property.</param>
    /// <param name="name">The property name.</param>
    /// <param name="maxLength">The longest accepted length.</param>
    /// <param name="required">Whether a missing or blank value is an error.</param>
    /// <param name="errors">Where problems are recorded.</param>
    /// <param name="label">What the property belongs to, for messages.</param>
    /// <returns>The trimmed text, or null when absent (optional) or invalid.</returns>
    private static string? ReadText(JsonElement parent, string name, int maxLength, bool required, List<string> errors, string label)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            if (required)
            {
                errors.Add($"{name} of {label} is required.");
            }

            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{name} of {label} must be a string.");
            return null;
        }

        var text = value.GetString()!.Trim();
        if (text.Length == 0)
        {
            if (required)
            {
                errors.Add($"{name} of {label} must not be blank.");
            }

            return null;
        }

        if (text.Length > maxLength)
        {
            errors.Add($"{name} of {label} must be at most {maxLength} characters (was {text.Length}).");
            return null;
        }

        return text;
    }

    /// <summary>Reads a required enum property by its exact name.</summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="parent">The object holding the property.</param>
    /// <param name="name">The property name.</param>
    /// <param name="errors">Where problems are recorded.</param>
    /// <param name="label">What the property belongs to.</param>
    /// <returns>The value, or null when absent or not an exact enum name.</returns>
    private static T? ReadEnum<T>(JsonElement parent, string name, List<string> errors, string label) where T : struct, Enum
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            errors.Add($"{name} of {label} is required.");
            return null;
        }

        if (!TryParseExact<T>(value, out var result))
        {
            errors.Add($"{name} of {label} must be one of: {string.Join(", ", Enum.GetNames<T>())}.");
            return null;
        }

        return result;
    }

    /// <summary>Parses a JSON string element as an exact (case-sensitive, non-numeric) enum name.</summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="value">The JSON element.</param>
    /// <param name="result">The parsed value.</param>
    /// <returns>True when the element is a string naming a member.</returns>
    private static bool TryParseExact<T>(JsonElement value, out T result) where T : struct, Enum
    {
        result = default;
        return value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text
            && Enum.GetNames<T>().Contains(text, StringComparer.Ordinal)
            && Enum.TryParse(text, ignoreCase: false, out result);
    }

    /// <summary>Reads a schema property, validates it structurally and returns it as compact JSON text.</summary>
    /// <param name="parent">The operation object.</param>
    /// <param name="name">inputSchema or outputSchema.</param>
    /// <param name="errors">Where problems are recorded.</param>
    /// <param name="label">The operation label.</param>
    /// <returns>The compact schema text, or null when missing or invalid.</returns>
    private static string? ReadSchema(JsonElement parent, string name, List<string> errors, string label)
    {
        if (!parent.TryGetProperty(name, out var schema))
        {
            errors.Add($"{name} of {label} is required.");
            return null;
        }

        var before = errors.Count;
        if (schema.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{name} of {label} must be a JSON Schema object.");
            return null;
        }

        ValidateSchema(schema, $"{name} of {label}", 0, errors);
        var text = JsonSerializer.Serialize(schema);
        if (text.Length > MaxSchemaLength)
        {
            errors.Add($"{name} of {label} must be at most {MaxSchemaLength} characters (was {text.Length}).");
        }

        return errors.Count > before ? null : text;
    }

    /// <summary>Structural JSON Schema check of one schema object, recursing into the keywords that hold schemas.</summary>
    /// <param name="schema">The schema (an object, or a boolean where a schema may be a boolean).</param>
    /// <param name="path">Where this schema sits, for messages.</param>
    /// <param name="depth">Current nesting depth.</param>
    /// <param name="errors">Where problems are recorded.</param>
    /// <remarks>
    /// Steps:
    /// 1. A boolean is a valid schema; anything else must be an object, within the depth limit.
    /// 2. "type" must be a known type name or an array of them; "enum" a non-empty array; "required" an array of strings;
    ///    "properties" an object whose values are schemas; "items" and "additionalProperties" a schema or boolean;
    ///    "description", "format" and "$schema" strings.
    /// 3. "x-" keywords (and any other keyword) are not interpreted, except that x-operationConfigSchema is itself a schema and is checked as one.
    /// </remarks>
    private static void ValidateSchema(JsonElement schema, string path, int depth, List<string> errors)
    {
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return;
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path} must be a schema object or a boolean.");
            return;
        }

        if (depth > MaxSchemaDepth)
        {
            errors.Add($"{path} is nested deeper than {MaxSchemaDepth} levels.");
            return;
        }

        foreach (var keyword in schema.EnumerateObject())
        {
            var where = $"{path}.{keyword.Name}";
            var value = keyword.Value;
            switch (keyword.Name)
            {
                case "type":
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        if (!SchemaTypeNames.Contains(value.GetString()!))
                        {
                            errors.Add($"{where} '{value.GetString()}' is not a JSON Schema type.");
                        }
                    }
                    else if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
                        && value.EnumerateArray().All(t => t.ValueKind == JsonValueKind.String && SchemaTypeNames.Contains(t.GetString()!)))
                    {
                        // A non-empty array of known type names.
                    }
                    else
                    {
                        errors.Add($"{where} must be a type name or a non-empty array of type names.");
                    }

                    break;
                case "enum":
                    if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
                    {
                        errors.Add($"{where} must be a non-empty array.");
                    }

                    break;
                case "required":
                    if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(r => r.ValueKind != JsonValueKind.String))
                    {
                        errors.Add($"{where} must be an array of strings.");
                    }

                    break;
                case "properties":
                    if (value.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"{where} must be an object of schemas.");
                    }
                    else
                    {
                        foreach (var property in value.EnumerateObject())
                        {
                            ValidateSchema(property.Value, $"{where}.{property.Name}", depth + 1, errors);
                        }
                    }

                    break;
                case "items":
                case "additionalProperties":
                case "x-operationConfigSchema":
                    ValidateSchema(value, where, depth + 1, errors);
                    break;
                case "description":
                case "format":
                case "$schema":
                    if (value.ValueKind != JsonValueKind.String)
                    {
                        errors.Add($"{where} must be a string.");
                    }

                    break;
            }
        }
    }

    /// <summary>Gets whether a connector type key is well formed.</summary>
    /// <param name="value">The candidate type key.</param>
    /// <returns>True when it starts with a letter or digit and holds only letters, digits, '.', '_' and '-'.</returns>
    private static bool IsValidConnectorType(string value) =>
        value.Length > 0
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
}

/// <summary>A connector manifest failed validation; <see cref="Errors"/> lists every problem found.</summary>
public sealed class ConnectorManifestException : InvalidOperationException
{
    /// <summary>The manifest that failed.</summary>
    public string ManifestName { get; }

    /// <summary>Every problem found, one message each.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>Creates the exception with all the problems.</summary>
    /// <param name="manifestName">The manifest that failed.</param>
    /// <param name="errors">Every problem found.</param>
    public ConnectorManifestException(string manifestName, IReadOnlyList<string> errors)
        : base($"Connector manifest '{manifestName}' is invalid: {string.Join(" ", errors)}")
    {
        ManifestName = manifestName;
        Errors = errors;
    }
}
