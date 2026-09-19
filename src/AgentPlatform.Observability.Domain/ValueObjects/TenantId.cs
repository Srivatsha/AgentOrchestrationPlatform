// File: TenantId.cs
// Strongly-typed identifier for a tenant, matching the `TenantId` UNIQUEIDENTIFIER
// column that appears on every tenant-scoped table in data-model-specification.md.
// Same local-stand-in rationale as RunId.cs in this folder: build-multitenancy-library
// (the chunk that actually owns tenant *resolution*) does not claim ownership of the
// `TenantId` value type itself in its own SKILL.md scope, and no shared-kernel project
// exists yet for these Tier 1 chunks to share cross-cutting ID types through. Expected
// to be superseded by a shared kernel package if one is introduced later.

namespace AgentPlatform.Observability.Domain.ValueObjects;

/// <summary>
/// Strongly-typed wrapper around the GUID that identifies a single tenant.
/// </summary>
/// <param name="Value">The underlying tenant identifier.</param>
public readonly record struct TenantId(Guid Value)
{
    /// <summary>
    /// One sentence: renders the underlying GUID in its standard string form.
    /// </summary>
    /// <returns>The GUID's string form, e.g. "3fa85f64-5717-4562-b3fc-2c963f66afa6".</returns>
    public override string ToString() => Value.ToString();
}
