// File: MappingEvaluator.cs
// Evaluates a JSON MAPPING (agent contracts, ADR 0002): a JSON object whose leaves are literals or binding expressions, resolved against the run's data into one
// new JSON object. It serves two properties: the data.transform node's "Mapping" (a deterministic reshaping step with no model) and an agent.invoke node's
// "InputBindings" (the named fields of a typed agent input). PURE like BindingResolver: no I/O, no clock, no randomness, no logging, so the orchestrator can call
// it inside RunTask and a replay gets the same answer from the same recorded history.
//
// SEMANTICS (the contract Studio authors against; deliberately tiny, there is no expression language, no code, no loops)
//   * An object maps to an object (members in order), an array to an array (elements in order).
//   * A STRING leaf that is exactly one binding, like "{{nodes.extract.output.result.total}}", takes the JSON type of what it points at (a number stays a number,
//     an object stays an object). Any other string is text: literal, or with bindings interpolated, exactly as BindingResolver.TryResolveJson does.
//   * Numbers, booleans and null are literals.
//   * A MISSING PATH IS AN ERROR (the node fails, Validation category, never retried), the same rule as every binding, unless the leaf is marked optional:
//     {"$optional": "{{nodes.x.output.y}}"} resolves to the value when the path exists and is not null, and otherwise the member (or array element) is OMITTED.
//     "$optional" is the only reserved key; an object that has it must have nothing else.
//   * Caps: the mapping text (64 KB), its depth (8), its number of JSON values (300), and the resolved object (128 KB), so a mapping cannot grow orchestration
//     state or an activity payload without bound. Credential assets are refused by BindingResolver wherever they appear.
// A resolved value is inserted VERBATIM and never re-scanned (single pass), so data cannot smuggle in new references.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>Evaluates JSON mappings of literals and bindings.</summary>
public static class MappingEvaluator
{
    /// <summary>The reserved key that marks a leaf optional.</summary>
    public const string OptionalKey = "$optional";

    /// <summary>Largest mapping text, in UTF-8 bytes.</summary>
    public const int MaxMappingBytes = 64 * 1024;

    /// <summary>Deepest nesting of objects and arrays in a mapping.</summary>
    public const int MaxDepth = 8;

    /// <summary>Most JSON values (objects, arrays and leaves) in one mapping.</summary>
    public const int MaxValues = 300;

    /// <summary>Largest resolved object, in UTF-8 bytes.</summary>
    public const int MaxOutputBytes = 128 * 1024;

    /// <summary>Checks a mapping's text without evaluating it: size, JSON validity, object root, depth, value count, the shape of every $optional, and the syntax of every binding.</summary>
    /// <param name="mappingJson">The mapping text.</param>
    /// <param name="error">An author-readable reason on failure.</param>
    /// <returns>True when the mapping is well formed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse under the size cap; the root must be a JSON object.
    /// 2. Walk every value counting depth and values; an object holding $optional must hold only it, with a string value.
    /// 3. Parse every string leaf as a binding template, so a malformed binding is reported before any run.
    /// </remarks>
    public static bool TryValidate(string? mappingJson, out string error)
    {
        error = string.Empty;
        if (!TryParse(mappingJson, out var document, out error))
        {
            return false;
        }

        using (document)
        {
            var count = 0;
            return Check(document.RootElement, "$", 1, ref count, out error);
        }
    }

    /// <summary>Resolves a mapping against a scope into one JSON object.</summary>
    /// <param name="mappingJson">The mapping text.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="outputJson">The resolved object on success.</param>
    /// <param name="error">An author-readable reason on failure, naming the mapping path and the failing reference (never a value).</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this call (so a node output read by many leaves is parsed once).</param>
    /// <returns>True when every non-optional leaf resolved.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Validate the mapping's shape and caps (see <see cref="TryValidate"/>).
    /// 2. Walk it: an object or array maps member by member; a string leaf resolves through BindingResolver.TryResolveJson; a $optional leaf is omitted when it does not resolve.
    /// 3. Refuse a resolved object over the output cap, and return it as compact JSON.
    /// </remarks>
    public static bool TryEvaluate(string? mappingJson, BindingScope scope, out string outputJson, out string error, BindingParseCache? cache = null)
    {
        outputJson = "{}";
        if (!TryParse(mappingJson, out var document, out error))
        {
            return false;
        }

        using var owned = cache is null ? new BindingParseCache() : null;
        cache ??= owned!;
        using (document)
        {
            var count = 0;
            if (!Check(document.RootElement, "$", 1, ref count, out error))
            {
                return false;
            }

            if (!Evaluate(document.RootElement, "$", scope, cache, out var node, out error) || node is null)
            {
                return false;
            }

            var json = node.ToJsonString();
            if (Encoding.UTF8.GetByteCount(json) > MaxOutputBytes)
            {
                error = $"The mapped object is larger than {MaxOutputBytes} bytes.";
                return false;
            }

            outputJson = json;
            return true;
        }
    }

    /// <summary>Every binding reference in a mapping's string leaves (empty when the mapping does not parse), so the orchestrator retains the outputs they read.</summary>
    /// <param name="mappingJson">The mapping text.</param>
    /// <returns>The references.</returns>
    public static IReadOnlyList<BindingReference> FindReferences(string? mappingJson)
    {
        var found = new List<BindingReference>();
        if (!TryParse(mappingJson, out var document, out _))
        {
            return found;
        }

        using (document)
        {
            Collect(document.RootElement, found, 1);
        }

        return found;
    }

    /// <summary>Parses the mapping text under the size cap and object-root rule.</summary>
    private static bool TryParse(string? mappingJson, out JsonDocument document, out string error)
    {
        document = null!;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(mappingJson))
        {
            error = "The mapping is empty.";
            return false;
        }

        if (Encoding.UTF8.GetByteCount(mappingJson) > MaxMappingBytes)
        {
            error = $"The mapping is larger than {MaxMappingBytes} bytes.";
            return false;
        }

        try
        {
            document = JsonDocument.Parse(mappingJson, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            error = "The mapping is not valid JSON.";
            return false;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            error = "The mapping must be a JSON object.";
            return false;
        }

        return true;
    }

    /// <summary>Checks one value of the mapping for caps, $optional shape and binding syntax.</summary>
    private static bool Check(JsonElement element, string path, int depth, ref int count, out string error)
    {
        error = string.Empty;
        if (depth > MaxDepth)
        {
            error = $"Mapping '{path}': nested more than {MaxDepth} levels deep.";
            return false;
        }

        if (++count > MaxValues)
        {
            error = $"The mapping has more than {MaxValues} values.";
            return false;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty(OptionalKey, out var optional))
                {
                    if (element.EnumerateObject().Count() != 1 || optional.ValueKind != JsonValueKind.String)
                    {
                        error = $"Mapping '{path}': an object with \"{OptionalKey}\" must hold only that key, with a binding string as its value.";
                        return false;
                    }

                    return CheckTemplate(optional.GetString()!, path, out error);
                }

                foreach (var member in element.EnumerateObject())
                {
                    if (!Check(member.Value, ChildPath(path, member.Name), depth + 1, ref count, out error))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (!Check(item, $"{path}[{index++}]", depth + 1, ref count, out error))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.String:
                return CheckTemplate(element.GetString()!, path, out error);
            default:
                return true;
        }
    }

    /// <summary>Checks a string leaf parses as a binding template.</summary>
    private static bool CheckTemplate(string text, string path, out string error)
    {
        error = string.Empty;
        if (BindingTemplate.ContainsBinding(text) && !BindingTemplate.TryParse(text, out _, out var parseError))
        {
            error = $"Mapping '{path}': {parseError}";
            return false;
        }

        return true;
    }

    /// <summary>Resolves one value; a null node with success means "omitted" (an optional leaf that did not resolve).</summary>
    private static bool Evaluate(JsonElement element, string path, BindingScope scope, BindingParseCache cache, out JsonNode? node, out string error)
    {
        node = null;
        error = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty(OptionalKey, out var optional))
                {
                    // Optional leaf: the value when the path exists and is not null, otherwise omitted.
                    if (BindingResolver.TryResolveJson(optional.GetString()!, scope, out var optionalJson, out _, cache))
                    {
                        node = JsonNode.Parse(optionalJson);
                    }

                    return true;
                }

                var obj = new JsonObject();
                foreach (var member in element.EnumerateObject())
                {
                    if (!Evaluate(member.Value, ChildPath(path, member.Name), scope, cache, out var child, out error))
                    {
                        return false;
                    }

                    if (child is not null || member.Value.ValueKind == JsonValueKind.Null)
                    {
                        obj[member.Name] = child;
                    }
                }

                node = obj;
                return true;
            case JsonValueKind.Array:
                var array = new JsonArray();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (!Evaluate(item, $"{path}[{index++}]", scope, cache, out var child, out error))
                    {
                        return false;
                    }

                    if (child is not null || item.ValueKind == JsonValueKind.Null)
                    {
                        array.Add(child);
                    }
                }

                node = array;
                return true;
            case JsonValueKind.String:
                if (!BindingResolver.TryResolveJson(element.GetString()!, scope, out var json, out var resolveError, cache))
                {
                    error = $"Mapping '{path}': {resolveError}";
                    return false;
                }

                node = JsonNode.Parse(json);
                return true;
            case JsonValueKind.Null:
                return true;
            default:
                node = JsonNode.Parse(element.GetRawText());
                return true;
        }
    }

    /// <summary>Collects the references of every string leaf.</summary>
    private static void Collect(JsonElement element, List<BindingReference> found, int depth)
    {
        if (depth > MaxDepth + 1)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var member in element.EnumerateObject())
                {
                    Collect(member.Value, found, depth + 1);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, found, depth + 1);
                }

                break;
            case JsonValueKind.String:
                found.AddRange(BindingResolver.FindReferences(element.GetString()));
                break;
        }
    }

    /// <summary>Extends a mapping path with a member name.</summary>
    private static string ChildPath(string path, string name) => path == "$" ? name : path + "." + name;
}
