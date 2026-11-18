// File: WorkflowVersionId.cs
// Strongly-typed identifier for an immutable, promoted workflow version, matching
// the `WorkflowVersions.WorkflowVersionId` UNIQUEIDENTIFIER column in
// data-model-specification.md. Same local-stand-in rationale as RunId.cs in this
// folder - no shared-kernel project exists yet for this Tier 1 chunk to draw the
// platform-wide type from.

namespace AgentPlatform.Observability.Domain.ValueObjects;

/// <summary>
/// Strongly-typed wrapper around the GUID that identifies a single promoted workflow version.
/// </summary>
/// <param name="Value">The underlying workflow version identifier.</param>
public readonly record struct WorkflowVersionId(Guid Value)
{
    /// <summary>
    /// One sentence: renders the underlying GUID in its standard string form.
    /// </summary>
    /// <returns>The GUID's string form, e.g. "3fa85f64-5717-4562-b3fc-2c963f66afa6".</returns>
    public override string ToString() => Value.ToString();
}
