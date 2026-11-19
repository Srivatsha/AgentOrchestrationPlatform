// File: LeaseSecret.cs
// The credential value a lease carries to its one caller: a set of named string fields (for example {"apiKey": "..."} or {"username": "...",
// "password": "..."}). Build-connector-credentials rules, each pinned by a test:
//   * It is delivered ONCE, in the lease response, and never persisted: it is not in security.CredentialLeases, not in an audit row, not in a log.
//   * It can not be printed or serialised by accident. This is a class (never a record, which would print its members); the only way to the
//     values is Reveal(), and ToString() is a fixed redacted marker. There are no public value properties for a serialiser to find.
// Domain code references nothing, so this type does not use the Secrets library; the infrastructure backend converts into it.

using System.Diagnostics;

namespace AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Named secret string fields with a redacted <see cref="ToString"/>.</summary>
[DebuggerDisplay("LeaseSecret [redacted], {Count} field(s)")]
public sealed class LeaseSecret
{
    private readonly Dictionary<string, string> _fields;

    /// <summary>Creates the secret from its fields (the dictionary is copied).</summary>
    /// <param name="fields">The named values; at least one is required.</param>
    /// <exception cref="ArgumentException">There are no fields: a lease with nothing to deliver is not a credential.</exception>
    public LeaseSecret(IReadOnlyDictionary<string, string> fields)
    {
        if (fields.Count == 0)
        {
            throw new ArgumentException("A lease secret needs at least one field.", nameof(fields));
        }

        _fields = new Dictionary<string, string>(fields, StringComparer.Ordinal);
    }

    /// <summary>Gets how many fields the secret holds (never their names or values).</summary>
    public int Count => _fields.Count;

    /// <summary>Returns a copy of the fields. Callers must not log or persist it.</summary>
    /// <returns>A new dictionary.</returns>
    public Dictionary<string, string> Reveal() => new(_fields, StringComparer.Ordinal);

    /// <summary>Returns a fixed redacted marker, never a name or a value.</summary>
    /// <returns>The marker text.</returns>
    public override string ToString() => "[redacted lease secret]";
}
