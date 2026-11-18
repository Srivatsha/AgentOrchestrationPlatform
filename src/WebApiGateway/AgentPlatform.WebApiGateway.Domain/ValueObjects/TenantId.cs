// File: TenantId.cs
// This chunk's own local TenantId value object, deliberately NOT
// AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId - Domain/Application cannot reference
// another component's Domain project (zero-ProjectReference rule), so this mirrors the same
// deviation build-workflow-registry's ledger entry already recorded and justified: the real
// MultiTenancy TenantId is used at the Infrastructure/Api boundary (where
// ITenantContextAccessor.Current is actually read from validated claims), then converted into
// this local type before crossing into Application/Domain. IWorkflowRunService's signature
// (component-technical-specification.md §3) names its second parameter "TenantId" generically,
// consistent with this being this component's own identifier type for that parameter.

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value tenant identifier, as resolved server-side from the caller's
/// validated claims - never accepted from a request body or query string (OWASP A01).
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
    /// <see cref="Guid.Empty"/>.</exception>
    public TenantId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A tenant identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
