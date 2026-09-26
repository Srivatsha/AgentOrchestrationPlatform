// File: ConnectorRegistryRecord.cs
// The EF Core-mapped persistence shape for connectors.ConnectorRegistry
// (data-model-specification.md §4.7). Deliberately separate from Domain.Entities.ConnectorDefinition:
// this type exists only so EF Core has something to materialize rows into/from, carries no
// invariant enforcement of its own, and is never referenced outside this Infrastructure project.

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to connectors.ConnectorRegistry. See <see cref="Domain.Entities.ConnectorDefinition"/> for the validated Domain equivalent.</summary>
public sealed class ConnectorRegistryRecord
{
    /// <summary>Maps to ConnectorRegistry.ConnectorId (PK).</summary>
    public Guid ConnectorId { get; set; }

    /// <summary>Maps to ConnectorRegistry.ConnectorType (UNIQUE).</summary>
    public string ConnectorType { get; set; } = string.Empty;

    /// <summary>Maps to ConnectorRegistry.DisplayName.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Maps to ConnectorRegistry.Version.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Navigation collection to this connector's declared capability rows.</summary>
    public List<ConnectorCapabilityRecord> Capabilities { get; set; } = new();
}
