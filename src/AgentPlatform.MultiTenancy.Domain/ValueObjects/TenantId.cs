// File: TenantId.cs
// Strongly-typed identifier for a tenant. It exists as its own file/type (rather than every
// component passing a bare Guid around) so that "which GUID is this" is answered by the type
// system: a TenantId can never be accidentally passed where a WorkflowId or UserId was expected,
// and Guid.Empty can never silently masquerade as "no tenant" - the constructor rejects it, and
// "no tenant resolved" is represented as TenantId? == null, never TenantId.Default.

namespace AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a tenant. Wraps the underlying
/// <c>tenancy.Tenants.TenantId</c> GUID primary key with a type that cannot be constructed
/// in an invalid ("empty") state.
/// </summary>
public readonly record struct TenantId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="TenantId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The tenant's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/> - an empty GUID is never a valid tenant identity, since this
    /// library's isolation guarantee depends on every tenant-scoped row carrying a real,
    /// distinguishable tenant identifier.</exception>
    public TenantId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A tenant identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>
    /// Generates a brand-new, random <see cref="TenantId"/>. Intended for provisioning a new
    /// tenant row, and for tests that need distinct tenant identities.
    /// </summary>
    /// <returns>A freshly generated, valid <see cref="TenantId"/>.</returns>
    public static TenantId New() => new(Guid.NewGuid());

    /// <summary>
    /// Attempts to parse a candidate string (typically a claim value) as a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="candidate">The raw string to parse, e.g. a JWT claim value.</param>
    /// <param name="tenantId">On success, the parsed <see cref="TenantId"/>; otherwise
    /// <c>default</c>.</param>
    /// <returns><c>true</c> if <paramref name="candidate"/> was a well-formed, non-empty GUID;
    /// <c>false</c> otherwise. Never throws - callers (resolution strategies) rely on this to
    /// treat a malformed claim the same as a missing one, per the OCP note in
    /// component-technical-specification.md §12 that a strategy returns null for "not found"
    /// rather than throwing.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Reject null/whitespace input immediately.
    /// 2. Delegate to Guid.TryParse for format validation.
    /// 3. Reject Guid.Empty even if it parsed successfully, since it is never a valid tenant.
    /// </remarks>
    public static bool TryParse(string? candidate, out TenantId tenantId)
    {
        if (string.IsNullOrWhiteSpace(candidate) ||
            !Guid.TryParse(candidate, out var parsed) ||
            parsed == Guid.Empty)
        {
            tenantId = default;
            return false;
        }

        tenantId = new TenantId(parsed);
        return true;
    }

    /// <summary>Returns the canonical GUID string form of this tenant identifier.</summary>
    public override string ToString() => Value.ToString();
}
