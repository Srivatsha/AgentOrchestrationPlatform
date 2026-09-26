// File: ConnectorCapabilityRecord.cs
// The EF Core-mapped persistence shape for connectors.ConnectorCapabilities
// (data-model-specification.md §4.7) - the normalized capability list, one row per
// (ConnectorId, Capability) pair, matching the table's own composite primary key.

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to connectors.ConnectorCapabilities.</summary>
public sealed class ConnectorCapabilityRecord
{
    /// <summary>Maps to ConnectorCapabilities.ConnectorId (PK part 1, FK to ConnectorRegistry).</summary>
    public Guid ConnectorId { get; set; }

    /// <summary>Maps to ConnectorCapabilities.Capability (PK part 2) — the string form of a <see cref="Domain.Enums.ConnectorCapabilityKind"/>.</summary>
    public string Capability { get; set; } = string.Empty;

    /// <summary>Navigation back to the owning registry row.</summary>
    public ConnectorRegistryRecord? Connector { get; set; }
}
