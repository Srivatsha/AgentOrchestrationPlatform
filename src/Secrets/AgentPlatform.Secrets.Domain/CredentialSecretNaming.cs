// File: CredentialSecretNaming.cs
// The ONE pure rule that names a customer credential in a vault: credentials/<tenant GUID, lower-case "D" format>/<target type>/<scope name>.
// The Credential Broker reads the secret under this name (StoreBackedSecretBackend) and the write-only login writer (ICredentialSecretWriter, build-browser-connection-wizard)
// stores it under the same name, so the two can never drift apart. Moved here from the Broker's StoreBackedSecretBackend (build-browser-connection-wizard A5).
//
// Rules (CC-F10 and the role-name injectivity argument in StoreBackedSecretBackend's header): the target type and the scope name are each ONE name segment: ASCII letters,
// digits and inner hyphens, at most 40 characters, checked on the RAW text before lower-casing (so characters that fold onto ASCII letters, such as the Kelvin sign, are refused
// and never collide), then lower-cased. '_' and '.' can therefore never occur inside a segment. A violation throws ArgumentException whose message never echoes the text.

namespace AgentPlatform.Secrets.Domain;

/// <summary>Builds and validates the vault name of a customer credential.</summary>
public static class CredentialSecretNaming
{
    /// <summary>The fixed first segment of every customer credential name.</summary>
    public const string Prefix = "credentials";

    /// <summary>Lower-cases and validates one name segment (letters, digits, inner hyphens; at most 40 characters).</summary>
    /// <param name="value">The target type or scope name.</param>
    /// <returns>The lower-case segment.</returns>
    /// <exception cref="ArgumentException">The value is not one valid segment (the message never echoes it).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Check the RAW text is ASCII letters, digits or hyphens only (CC-F10), before any case folding.
    /// 2. Lower-case it and require it to be a valid <see cref="SecretName"/> segment (no leading or trailing hyphen, at most 40 characters).
    /// </remarks>
    public static string Segment(string value)
    {
        var raw = value ?? string.Empty;
        var lower = raw.ToLowerInvariant();
        if (!raw.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-') || !SecretName.TryCreate(lower, out _))
        {
            throw new ArgumentException("A credential target type and scope name must each be one segment of letters, digits and hyphens (at most 40 characters).");
        }

        return lower;
    }

    /// <summary>Tests whether a value is one valid segment, without throwing.</summary>
    /// <param name="value">The candidate text.</param>
    /// <returns>True when <see cref="Segment"/> would accept it.</returns>
    public static bool IsValidSegment(string? value)
    {
        try
        {
            _ = Segment(value ?? string.Empty);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Builds the logical name of a static credential: credentials/&lt;tenant GUID&gt;/&lt;target&gt;/&lt;scope&gt;.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased here).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased here).</param>
    /// <returns>The validated secret name.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static SecretName StaticName(Guid tenantId, string targetType, string scopeName) =>
        new($"{Prefix}/{tenantId:D}/{Segment(targetType)}/{Segment(scopeName)}");
}
