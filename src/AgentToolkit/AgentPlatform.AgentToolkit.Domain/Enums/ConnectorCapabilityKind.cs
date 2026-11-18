// File: ConnectorCapabilityKind.cs
// Strongly-typed mirror of the free-text Capability values stored in
// connectors.ConnectorCapabilities.Capability (data-model-specification.md §4.7/§8.7). Kept as
// its own file/enum, rather than reusing a string constant, so a Domain ConnectorDefinition can
// express its capability set with compiler-checked values instead of magic strings, while the
// Infrastructure persistence layer maps enum <-> string at the one boundary that needs strings.

namespace AgentPlatform.AgentToolkit.Domain.Enums;

/// <summary>
/// One declared capability a connector implementation may support, matching the DB column's
/// documented value set ('Screenshot' | 'ScreenRecording' | 'FileUpload' | ...). The DB column
/// is intentionally open-ended (a comment, not a CHECK constraint or ref table) to let a future
/// connector declare a new capability without a schema change; this enum is extended in step
/// with that column whenever a genuinely new capability is introduced.
/// </summary>
public enum ConnectorCapabilityKind
{
    /// <summary>The connector can capture a still image of its current target state (<see cref="AgentPlatform.AgentToolkit.Application.Interfaces.ISupportsScreenshot"/>).</summary>
    Screenshot = 0,

    /// <summary>The connector can record continuous video/session activity for audit/evidence purposes.</summary>
    ScreenRecording = 1,

    /// <summary>The connector can transfer a file to or from the target system.</summary>
    FileUpload = 2
}
