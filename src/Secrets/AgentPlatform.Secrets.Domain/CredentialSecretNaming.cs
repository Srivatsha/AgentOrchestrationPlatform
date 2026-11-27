// File: CredentialSecretNaming.cs
// The ONE pure rule that names a customer credential in a vault: credentials/<tenant GUID, lower-case "D" format>/<target type>/<scope name>.
// The Credential Broker reads the secret under this name (StoreBackedSecretBackend), the Broker's presence check asks about the same name, and the Platform API and the Runner show the
// same name to a person who must store a login (build-project-connections R3, owner 2026-11-26: logins reach the vault only from the vault team; the platform never writes one). Moved
// here from the Broker's StoreBackedSecretBackend (build-browser-connection-wizard A5). R3-B4 / SE-R01: the dynamic ROLE name (RoleName) moved here too, and EntryName chooses between the
// two forms by the non-secret setting CredentialLogins:VaultEntryForm so what is shown always follows the branch the Broker really takes.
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

    /// <summary>
    /// Builds the vault ROLE name of a (tenant, target, scope) triple for a backend that issues dynamic credentials (HashiCorp database engine): "t" + 32 hex digits + "_" + target + "_" + scope.
    /// The ONE pure function (build-project-connections R3-B4, SE-R01), moved here from the Broker's StoreBackedSecretBackend. Injective because a segment never holds '_' or '.'.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased here).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased here).</param>
    /// <returns>The role name.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static string RoleName(Guid tenantId, string targetType, string scopeName) =>
        $"t{tenantId:N}_{Segment(targetType)}_{Segment(scopeName)}";

    /// <summary>
    /// The name a person is told to store a login under: the LOGICAL name only (own tenant id, target, scope), never an adapter's mount, path prefix or flattened physical name (SE-R06).
    /// It follows the branch the Broker's backend really takes: <see cref="VaultEntryForm.Static"/> is credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt;, <see cref="VaultEntryForm.DynamicRole"/> is the role name.
    /// </summary>
    /// <param name="form">Which form the Broker's backend reads (the non-secret setting CredentialLogins:VaultEntryForm, which must match the Broker).</param>
    /// <param name="tenantId">The tenant (from the validated principal or the run).</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>The logical entry name.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static string EntryName(VaultEntryForm form, Guid tenantId, string targetType, string scopeName) =>
        form == VaultEntryForm.DynamicRole ? RoleName(tenantId, targetType, scopeName) : StaticName(tenantId, targetType, scopeName).Value;
}

/// <summary>Which name the Credential Broker's backend reads a login under (SE-R01): a static secret path or a dynamic role. Chosen by the non-secret setting CredentialLogins:VaultEntryForm.</summary>
public enum VaultEntryForm
{
    /// <summary>A static secret named credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt; (Azure Key Vault, Conjur, Development, a static HashiCorp KV store). The default.</summary>
    Static,

    /// <summary>A dynamic role named t&lt;tenant&gt;_&lt;target&gt;_&lt;scope&gt; (HashiCorp database engine today).</summary>
    DynamicRole,
}

/// <summary>Parses the VaultEntryForm setting.</summary>
public static class VaultEntryForms
{
    /// <summary>The configuration key of the non-secret setting (read by the Platform API, the Runner and the Broker).</summary>
    public const string SettingKey = "CredentialLogins:VaultEntryForm";

    /// <summary>Parses the setting.</summary>
    /// <param name="text">The configured text: empty or Static, or DynamicRole (case-insensitive).</param>
    /// <returns>The form; Static when empty.</returns>
    /// <exception cref="ArgumentException">Any other value (the host then refuses to start; the message never echoes it).</exception>
    public static VaultEntryForm Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("Static", StringComparison.OrdinalIgnoreCase))
        {
            return VaultEntryForm.Static;
        }

        if (text.Trim().Equals("DynamicRole", StringComparison.OrdinalIgnoreCase))
        {
            return VaultEntryForm.DynamicRole;
        }

        throw new ArgumentException(SettingKey + " must be Static or DynamicRole.");
    }
}
