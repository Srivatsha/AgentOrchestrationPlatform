// File: ConnectorOperationEnums.cs
// Typed mirrors of the constrained text columns of connectors.ConnectorOperations (migration 0044):
// Status, SideEffect and Risk. Each is a CHECK-constrained set in the database, so the Domain can
// speak in enums while Infrastructure maps enum <-> text at the one boundary that needs strings.

namespace AgentPlatform.AgentToolkit.Domain.Enums;

/// <summary>Whether a connector operation can run. Available means a runtime exists and is tested; Planned means described only and must never run.</summary>
public enum ConnectorOperationStatus
{
    /// <summary>The connector has a runtime for the operation.</summary>
    Available = 0,

    /// <summary>The operation is described in the catalog only; every attempt to save, publish, promote or run it is refused.</summary>
    Planned = 1
}

/// <summary>Whether an operation only reads from the target system or can change it.</summary>
public enum ConnectorOperationSideEffect
{
    /// <summary>The operation does not change the target.</summary>
    Read = 0,

    /// <summary>The operation can change the target.</summary>
    Write = 1
}

/// <summary>How carefully an operation should be reviewed.</summary>
public enum ConnectorOperationRisk
{
    /// <summary>An ordinary operation.</summary>
    Normal = 0,

    /// <summary>An operation that can expose or alter sensitive state (script injection, browser data, input blocking).</summary>
    High = 1
}
