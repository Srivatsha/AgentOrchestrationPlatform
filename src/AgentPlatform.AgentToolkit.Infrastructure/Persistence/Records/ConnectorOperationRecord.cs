// File: ConnectorOperationRecord.cs
// The EF Core-mapped persistence shape for connectors.ConnectorOperations (migration 0044). Written only by
// EfConnectorCatalogStore.UpsertAsync (the startup registration of a runtime connector, Source = 'Builtin'); the
// Planned connectors' rows are written by the migration. No API endpoint writes them.

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to connectors.ConnectorOperations.</summary>
public sealed class ConnectorOperationRecord
{
    /// <summary>Maps to OperationId (PK).</summary>
    public Guid OperationId { get; set; }

    /// <summary>Maps to ConnectorType (FK to ConnectorRegistry.ConnectorType).</summary>
    public string ConnectorType { get; set; } = string.Empty;

    /// <summary>Maps to OperationKey (unique with ConnectorType).</summary>
    public string OperationKey { get; set; } = string.Empty;

    /// <summary>Maps to DisplayName.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Maps to Category.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Maps to Description.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Maps to InputSchema (JSON text).</summary>
    public string InputSchema { get; set; } = "{}";

    /// <summary>Maps to OutputSchema (JSON text).</summary>
    public string OutputSchema { get; set; } = "{}";

    /// <summary>Maps to SideEffect ('Read' or 'Write').</summary>
    public string SideEffect { get; set; } = "Read";

    /// <summary>Maps to CredentialScopeHint (nullable).</summary>
    public string? CredentialScopeHint { get; set; }

    /// <summary>Maps to Risk ('Normal' or 'High').</summary>
    public string Risk { get; set; } = "Normal";

    /// <summary>Maps to Status ('Available' or 'Planned').</summary>
    public string Status { get; set; } = "Planned";

    /// <summary>Maps to MinConnectorVersion.</summary>
    public string MinConnectorVersion { get; set; } = "1.0.0";

    /// <summary>Maps to SortOrder.</summary>
    public int SortOrder { get; set; }

    /// <summary>Maps to IsInternal (NOT NULL, default 0, migration 0047): an engine entry hidden from tool authors.</summary>
    public bool IsInternal { get; set; }

    /// <summary>Maps to SchemaVersion (NOT NULL, at least 1): rises by 1 each time the registrar sees a changed input or output schema.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Maps to Source (NOT NULL): Builtin, Migration or Definition.</summary>
    public string Source { get; set; } = "Builtin";
}
