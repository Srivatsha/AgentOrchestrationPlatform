// File: CalculateNodeOptions.cs
// Strongly-typed view over a "transform.calculate" GraphNode's Properties bag (build-calculate-step):
//   Values          - the authored "Values to calculate" text, one "name = expression" per line (bindable input; see src/Expressions/GRAMMAR.md)
//   ValuesResolved  - added by the orchestrator when the expressions use bindings: a JSON object { "<reference>": { "v": <json> } | { "e": "<message>" } } produced by
//                     CalculateBindings (never authored). The executor reads values from it and never resolves or parses them again.
// Nothing here reads the tenant, the clock or the environment.

using System.Text.Json;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one transform.calculate node.</summary>
public sealed class CalculateNodeOptions
{
    /// <summary>The authored lines.</summary>
    public required string Values { get; init; }

    /// <summary>The resolved binding values as JSON by reference text (the "v" entries); empty when the expressions use no bindings.</summary>
    public IReadOnlyDictionary<string, string> ResolvedValues { get; init; } = new Dictionary<string, string>();

    /// <summary>The reasons given for references that did not resolve (the "e" entries), by reference text.</summary>
    public IReadOnlyDictionary<string, string> UnresolvedReasons { get; init; } = new Dictionary<string, string>();

    /// <summary>Reads the options from a node's properties.</summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>The options.</returns>
    /// <exception cref="InvalidOperationException">When the node has no Values, or its resolved copy is malformed.</exception>
    /// <remarks>Steps: require a non-blank Values; when ValuesResolved is present parse it as an object whose members are { "v": value } or { "e": message }.</remarks>
    public static CalculateNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("Values", out var values) || string.IsNullOrWhiteSpace(values))
        {
            throw new InvalidOperationException("A 'transform.calculate' node needs 'Values' (one 'name = expression' per line).");
        }

        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        var unresolved = new Dictionary<string, string>(StringComparer.Ordinal);
        if (properties.TryGetValue("ValuesResolved", out var resolvedJson) && !string.IsNullOrWhiteSpace(resolvedJson))
        {
            try
            {
                using var document = JsonDocument.Parse(resolvedJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("The node's resolved values are not an object.");
                }

                foreach (var entry in document.RootElement.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("v", out var value))
                    {
                        resolved[entry.Name] = value.GetRawText();
                    }
                    else if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("e", out var reason))
                    {
                        unresolved[entry.Name] = reason.GetString() ?? string.Empty;
                    }
                    else
                    {
                        throw new InvalidOperationException("The node's resolved values are malformed.");
                    }
                }
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The node's resolved values are not valid JSON.");
            }
        }

        return new CalculateNodeOptions { Values = values, ResolvedValues = resolved, UnresolvedReasons = unresolved };
    }
}
