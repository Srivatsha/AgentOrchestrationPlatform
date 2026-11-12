// File: ToolArgumentValidator.cs
// Checks the arguments a model produced for a tool call against the pinned tool version's input
// schema BEFORE anything is dispatched. Model output is untrusted: it must be a bounded JSON object
// whose keys are declared by the schema, that carries every required key, and whose values have the
// declared top-level types. It is deliberately a small, top-level check (required, properties, type,
// additionalProperties), not a full JSON Schema engine: the point is that the model can only fill the
// slots the tool author declared. Nested validation is the target API's job.

using System.Text.Json;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Validates model-supplied tool arguments against a tool version's input schema.</summary>
public static class ToolArgumentValidator
{
    /// <summary>The largest argument document, in characters, that is accepted.</summary>
    public const int MaxArgumentsCharacters = 8000;

    private const int MaxDepth = 16;

    /// <summary>
    /// Validates the arguments.
    /// </summary>
    /// <param name="argumentsJson">The raw arguments text from the model.</param>
    /// <param name="inputSchemaJson">The pinned tool version's input schema (JSON Schema).</param>
    /// <param name="arguments">On success, the parsed argument object (a clone safe to use after this call).</param>
    /// <param name="error">On failure, a short reason that is safe to feed back to the model (never echoes values).</param>
    /// <returns>True when the arguments are acceptable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an oversized document.
    /// 2. Parse with a depth limit; refuse anything that is not a JSON object.
    /// 3. Read the schema's properties, required list and additionalProperties flag.
    /// 4. Refuse a duplicate key (a parser would otherwise keep only one of them), a key the schema does not declare
    ///    (unless additionalProperties is true), a missing required key, and a value whose JSON kind matches none of
    ///    the declared top-level types (a single type name, or every name in a type array such as ["string","null"]).
    /// </remarks>
    public static bool TryValidate(string argumentsJson, string inputSchemaJson, out JsonElement arguments, out string error)
    {
        arguments = default;
        error = string.Empty;

        if (argumentsJson.Length > MaxArgumentsCharacters)
        {
            error = $"The arguments are larger than the {MaxArgumentsCharacters} character limit.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(argumentsJson, new JsonDocumentOptions { MaxDepth = MaxDepth });
        }
        catch (JsonException)
        {
            error = "The arguments are not valid JSON.";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The arguments must be a JSON object.";
                return false;
            }

            using var schemaDocument = JsonDocument.Parse(inputSchemaJson);
            var schema = schemaDocument.RootElement;
            var properties = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object
                ? p : (JsonElement?)null;
            var additionalAllowed = schema.ValueKind == JsonValueKind.Object
                && schema.TryGetProperty("additionalProperties", out var ap) && ap.ValueKind == JsonValueKind.True;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var argument in root.EnumerateObject())
            {
                if (!seen.Add(argument.Name))
                {
                    error = $"The argument '{Truncate(argument.Name)}' appears more than once.";
                    return false;
                }

                if (properties is null || !properties.Value.TryGetProperty(argument.Name, out var declared))
                {
                    if (!additionalAllowed)
                    {
                        error = "The arguments include a key the tool does not declare.";
                        return false;
                    }

                    continue;
                }

                if (declared.ValueKind == JsonValueKind.Object
                    && declared.TryGetProperty("type", out var type)
                    && !TypeMatches(type, argument.Value))
                {
                    error = $"The argument '{Truncate(argument.Name)}' does not have the declared type.";
                    return false;
                }
            }

            if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
            {
                foreach (var name in required.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!))
                {
                    if (!root.TryGetProperty(name, out _))
                    {
                        error = $"The required argument '{Truncate(name)}' is missing.";
                        return false;
                    }
                }
            }

            arguments = root.Clone();
            return true;
        }
    }

    /// <summary>Whether a value satisfies a schema's <c>type</c> keyword, which is a type name or an array of type names.</summary>
    /// <param name="type">The <c>type</c> keyword's value.</param>
    /// <param name="value">The supplied value.</param>
    /// <returns>True when the value matches the single name, or any name in the array; a keyword of any other shape is not this check's job and matches.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A string is checked as one type name.
    /// 2. An array is satisfied when at least one listed (string) name matches; an empty array matches nothing.
    /// 3. Anything else is ignored (matches).
    /// </remarks>
    private static bool TypeMatches(JsonElement type, JsonElement value)
    {
        if (type.ValueKind == JsonValueKind.String)
        {
            return KindMatches(type.GetString(), value);
        }

        if (type.ValueKind == JsonValueKind.Array)
        {
            return type.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && KindMatches(t.GetString(), value));
        }

        return true;
    }

    /// <summary>Whether a JSON value's kind matches a JSON Schema primitive type name.</summary>
    /// <param name="type">The declared type (string, integer, number, boolean, object, array, null).</param>
    /// <param name="value">The supplied value.</param>
    /// <returns>True when it matches; an unknown type name matches anything (it is not this check's job to reject it).</returns>
    private static bool KindMatches(string? type, JsonElement value) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true
    };

    /// <summary>Caps a name echoed in an error so a huge model-chosen key cannot bloat the context.</summary>
    /// <param name="text">The text.</param>
    /// <returns>At most 60 characters.</returns>
    private static string Truncate(string text) => text.Length <= 60 ? text : text[..60];
}
