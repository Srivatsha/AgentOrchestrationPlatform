// File: WorkflowVersionStatus.cs
// Mirrors ref.WorkflowVersionStatusCodes' three seeded rows (Draft/Promoted/Archived) as a real
// enum inside Domain, rather than a magic string threaded through business logic. The seeded
// ref table remains the source of truth for the string values persisted to
// registry.WorkflowVersions.Status (see WorkflowVersionStatusExtensions in the same namespace
// for the two-way mapping); this enum exists so Domain code (WorkflowVersion.EnsureMutable, etc.)
// reads as a switch over named cases instead of string comparisons.

namespace AgentPlatform.WorkflowRegistry.Domain.Enums;

/// <summary>The lifecycle state of a <c>registry.WorkflowVersions</c> row.</summary>
public enum WorkflowVersionStatus
{
    /// <summary>Editable by its author. The only status a version's <c>GraphDocument</c> may be
    /// mutated in.</summary>
    Draft,

    /// <summary>Live in at least one environment; read-only per <c>ref.WorkflowVersionStatusCodes.IsImmutable</c>.</summary>
    Promoted,

    /// <summary>Superseded, retained for history; also immutable.</summary>
    Archived
}

/// <summary>Two-way mapping between <see cref="WorkflowVersionStatus"/> and the string values
/// seeded into <c>ref.WorkflowVersionStatusCodes</c>.</summary>
public static class WorkflowVersionStatusExtensions
{
    /// <summary>Converts a status enum value to its <c>ref.WorkflowVersionStatusCodes.StatusCode</c> string.</summary>
    /// <param name="status">The status to convert.</param>
    /// <returns>The exact seeded string (<c>"Draft"</c>, <c>"Promoted"</c>, or <c>"Archived"</c>).</returns>
    public static string ToCode(this WorkflowVersionStatus status) => status switch
    {
        WorkflowVersionStatus.Draft => "Draft",
        WorkflowVersionStatus.Promoted => "Promoted",
        WorkflowVersionStatus.Archived => "Archived",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unhandled workflow version status.")
    };

    /// <summary>Parses a <c>ref.WorkflowVersionStatusCodes.StatusCode</c> string back into the enum.</summary>
    /// <param name="code">The persisted status code string.</param>
    /// <returns>The matching <see cref="WorkflowVersionStatus"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="code"/> does not
    /// match one of the three seeded codes - a sign the ref table and this enum have drifted.</exception>
    public static WorkflowVersionStatus ParseCode(string code) => code switch
    {
        "Draft" => WorkflowVersionStatus.Draft,
        "Promoted" => WorkflowVersionStatus.Promoted,
        "Archived" => WorkflowVersionStatus.Archived,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unrecognized workflow version status code.")
    };
}
