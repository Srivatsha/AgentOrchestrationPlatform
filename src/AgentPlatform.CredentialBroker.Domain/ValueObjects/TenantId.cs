// File: TenantId.cs
// A thin, strongly-typed wrapper over the Guid identifying a tenancy.Tenants row - used here
// only to carry the tenant a run belongs to through the quota check. See RunId.cs's header
// for why this is a local value type rather than a shared-kernel one.

namespace AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// Identifies one <c>tenancy.Tenants</c> row. Equality is by value.
/// </summary>
public readonly record struct TenantId
{
    /// <summary>The underlying tenant identifier.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="TenantId"/> wrapping the given <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public TenantId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("TenantId cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Renders the underlying Guid, for logging and audit rows.</summary>
    public override string ToString() => Value.ToString();
}
