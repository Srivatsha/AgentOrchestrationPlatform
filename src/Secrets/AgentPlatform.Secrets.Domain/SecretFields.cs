// File: SecretFields.cs
// The named string fields of a credential that a vault issued (for example {"apiKey": "..."} or {"username": "...", "password": "..."}).
// Like SecretValue the material is held privately and reachable ONLY through Reveal(), so it can not be serialised, interpolated or printed by
// accident: there is no public property that exposes a value, ToString() is a fixed redacted marker, and a debugger shows the count only.
// This is a class, never a record (a record would print its members).

using System.Diagnostics;

namespace AgentPlatform.Secrets.Domain;

/// <summary>An immutable set of named secret string fields with a redacted <see cref="ToString"/>.</summary>
[DebuggerDisplay("SecretFields [redacted], {Count} field(s)")]
public sealed class SecretFields
{
    private readonly Dictionary<string, string> _fields;

    /// <summary>Creates the set (the dictionary is copied).</summary>
    /// <param name="fields">The named values; names are matched case-sensitively.</param>
    public SecretFields(IReadOnlyDictionary<string, string> fields)
    {
        _fields = new Dictionary<string, string>(fields, StringComparer.Ordinal);
    }

    /// <summary>Gets how many fields the set holds (never their names or values).</summary>
    public int Count => _fields.Count;

    /// <summary>Returns a copy of the fields. Callers must not log or persist it.</summary>
    /// <returns>A new dictionary.</returns>
    public Dictionary<string, string> Reveal() => new(_fields, StringComparer.Ordinal);

    /// <summary>Returns a fixed redacted marker, never a name or a value.</summary>
    /// <returns>The marker text.</returns>
    public override string ToString() => "[redacted secret fields]";
}
