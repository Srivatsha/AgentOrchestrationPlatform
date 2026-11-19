// File: SecretName.cs
// The logical name of a platform secret (for example "artifacts/kek-ring"). A name is NOT a vault location: each adapter maps it to its own
// physical path. The allow-pattern is deliberately the intersection of what every supported vault accepts (Azure Key Vault is the strictest:
// letters, digits and hyphens), so a name valid here is valid everywhere. It also makes path traversal ("..", leading or doubled "/", "\",
// "%", ".") impossible by construction, which is the injection and SSRF defence for every adapter that builds a URL from a name.

using System.Text.RegularExpressions;

namespace AgentPlatform.Secrets.Domain;

/// <summary>A validated logical secret name: 1 to 4 segments of lower-case letters, digits and inner hyphens, separated by "/".</summary>
public readonly partial record struct SecretName
{
    private const int MaxLength = 120;

    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?(/[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?){0,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>Gets the logical name text.</summary>
    public string Value { get; }

    /// <summary>Creates a name, validating it.</summary>
    /// <param name="value">The logical name.</param>
    /// <exception cref="ArgumentException">When the name does not match the allow-pattern (the message never echoes the name).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject null, empty or over-long names.
    /// 2. Match the allow-pattern (segments of [a-z0-9-], no leading or trailing hyphen, no dots, no backslash, no percent, no empty segment).
    /// </remarks>
    public SecretName(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || !Pattern().IsMatch(value))
        {
            throw new ArgumentException("A secret name must be 1 to 4 '/'-separated segments of lower-case letters, digits and hyphens.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Gets the name with "/" replaced by "-" (for vaults whose names have no hierarchy).</summary>
    public string Flattened => Value.Replace('/', '-');

    /// <summary>Returns a redacted placeholder, never the name: logical names are not secrets, but they are not logged either (docs/secrets.md), so an accidental interpolation or default formatting cannot put one in a log line. Read <see cref="Value"/> deliberately when the name is needed.</summary>
    /// <returns>The fixed text "[secret-name]".</returns>
    public override string ToString() => "[secret-name]";

    /// <summary>Tries to create a name.</summary>
    /// <param name="value">Candidate text.</param>
    /// <param name="name">The name when valid.</param>
    /// <returns>True when valid.</returns>
    public static bool TryCreate(string? value, out SecretName name)
    {
        if (!string.IsNullOrEmpty(value) && value.Length <= MaxLength && Pattern().IsMatch(value))
        {
            name = new SecretName(value);
            return true;
        }

        name = default;
        return false;
    }
}
