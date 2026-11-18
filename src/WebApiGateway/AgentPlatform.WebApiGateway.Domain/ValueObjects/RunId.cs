// File: RunId.cs
// Strongly-typed identifier for an execution.RunHistory row, matching
// component-technical-specification.md §3's IWorkflowRunService.StartRunAsync return type
// (Task<RunId>) exactly. Kept as its own type rather than a bare Guid/string so a RunId can
// never be silently passed where a WorkflowId or TenantId was expected - the same rationale
// build-workflow-registry's own ValueObjects/WorkflowId.cs documents. This chunk's own Domain
// project cannot reference another component's Domain (AgentPlatform.MultiTenancy.Domain,
// AgentPlatform.WorkflowRegistry.Domain) per the Project structure convention's zero-
// ProjectReference rule, so every identifier this component's Application/Domain layers use is
// its own local value object, even where a same-shaped type already exists elsewhere - the same
// deviation build-workflow-registry's own ledger entry recorded and justified for the identical
// reason.

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a run (<c>execution.RunHistory.RunId</c>). Also
/// serves as the Durable Task Framework orchestration instance id this run dispatches under -
/// see <c>WorkflowRun.DtfInstanceId</c> for why the two are related but not force-conflated.
/// </summary>
public readonly record struct RunId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="RunId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The run's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public RunId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A run identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Generates a brand-new, random <see cref="RunId"/> for a newly started run.</summary>
    /// <returns>A freshly generated, valid <see cref="RunId"/>.</returns>
    public static RunId New() => new(Guid.NewGuid());

    /// <summary>
    /// Parses a canonical GUID string (as returned by a route value or a DTF instance id) into a
    /// <see cref="RunId"/>.
    /// </summary>
    /// <param name="value">The candidate string.</param>
    /// <param name="runId">The parsed <see cref="RunId"/> on success; <c>default</c> otherwise.</param>
    /// <returns><c>true</c> if <paramref name="value"/> was a well-formed, non-empty GUID.</returns>
    public static bool TryParse(string? value, out RunId runId)
    {
        if (Guid.TryParse(value, out var guid) && guid != Guid.Empty)
        {
            runId = new RunId(guid);
            return true;
        }

        runId = default;
        return false;
    }

    /// <summary>Returns the canonical GUID string form of this identifier, also used as the DTF instance id.</summary>
    public override string ToString() => Value.ToString();
}
