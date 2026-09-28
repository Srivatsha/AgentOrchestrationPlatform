// File: UserId.cs
// Strongly-typed identifier for the authenticated caller (tenancy.Users.UserId), read from the
// validated "sub" claim - never accepted from a request body. Used by IApprovalTaskService's
// mirrored ResolveAsync signature (see IApprovalTaskId.cs and
// Application/Interfaces/IApprovalTaskService.cs's file headers).

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>Immutable, equality-by-value identifier for the authenticated user making a request.</summary>
public readonly record struct UserId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="UserId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The user's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public UserId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A user identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>
    /// Parses a validated claim value into a <see cref="UserId"/>.
    /// </summary>
    /// <param name="value">The candidate claim value string.</param>
    /// <param name="userId">The parsed <see cref="UserId"/> on success; <c>default</c> otherwise.</param>
    /// <returns><c>true</c> if <paramref name="value"/> was a well-formed, non-empty GUID.</returns>
    public static bool TryParse(string? value, out UserId userId)
    {
        if (Guid.TryParse(value, out var guid) && guid != Guid.Empty)
        {
            userId = new UserId(guid);
            return true;
        }

        userId = default;
        return false;
    }

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
