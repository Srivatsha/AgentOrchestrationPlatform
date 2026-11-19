// File: DataTransformNodeOptions.cs
// Strongly-typed view over a "data.transform" GraphNode's Properties bag (agent contracts, ADR 0002):
//   Mapping           - the authored JSON mapping (bindable input; see MappingEvaluator for the format)
//   MappingResolved   - added by the orchestrator when the mapping held bindings: the mapping already resolved to one JSON object (never authored)
//   OutputSchemaJson  - optional JSON Schema the mapped object must satisfy; downstream typed bindings and the promotion check read it too (config)
// Nothing here reads the tenant, the clock or the environment.

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one data.transform node.</summary>
public sealed class DataTransformNodeOptions
{
    /// <summary>The authored mapping text, or null when absent.</summary>
    public string? Mapping { get; init; }

    /// <summary>The mapping after binding resolution, or null when the orchestrator did not resolve any (the mapping held no bindings).</summary>
    public string? MappingResolved { get; init; }

    /// <summary>The declared output schema, or null when none is declared.</summary>
    public string? OutputSchemaJson { get; init; }

    /// <summary>Reads the options from a node's properties.</summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>The options.</returns>
    /// <exception cref="InvalidOperationException">When the node has no Mapping.</exception>
    public static DataTransformNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("Mapping", out var mapping) || string.IsNullOrWhiteSpace(mapping))
        {
            throw new InvalidOperationException("A 'data.transform' node needs a 'Mapping' (a JSON object of field names to bindings or values).");
        }

        return new DataTransformNodeOptions
        {
            Mapping = mapping,
            MappingResolved = properties.TryGetValue("MappingResolved", out var resolved) && !string.IsNullOrWhiteSpace(resolved) ? resolved : null,
            OutputSchemaJson = properties.TryGetValue("OutputSchemaJson", out var schema) && !string.IsNullOrWhiteSpace(schema) ? schema : null,
        };
    }
}
