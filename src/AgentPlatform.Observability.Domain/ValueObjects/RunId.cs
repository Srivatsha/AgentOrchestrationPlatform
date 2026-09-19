// File: RunId.cs
// Strongly-typed identifier for a workflow run, matching the `RunHistory.RunId`
// UNIQUEIDENTIFIER column described in data-model-specification.md and referenced
// throughout component-technical-specification.md (e.g. ITraceEnricher.EnrichCurrentTrace).
// No shared-kernel project exists yet across the Tier 1 chunks building in parallel
// (build-observability-library, build-data-model-migrations, build-multitenancy-library) -
// none of those chunks' own SKILL.md scopes claim ownership of a cross-cutting ID-types
// package. This is a local, minimal stand-in scoped to this library's own §13 contracts,
// not a claim of ownership over the platform-wide type; it is expected to be superseded
// by a shared kernel package if one is introduced later, not duplicated indefinitely.
// See the ledger note on this chunk's Pre-Start row in .claude/build-status.md.

namespace AgentPlatform.Observability.Domain.ValueObjects;

/// <summary>
/// Strongly-typed wrapper around the GUID that identifies a single workflow run.
/// </summary>
/// <param name="Value">The underlying run identifier.</param>
public readonly record struct RunId(Guid Value)
{
    /// <summary>
    /// One sentence: renders the underlying GUID in its standard string form.
    /// </summary>
    /// <returns>The GUID's string form, e.g. "3fa85f64-5717-4562-b3fc-2c963f66afa6".</returns>
    public override string ToString() => Value.ToString();
}
