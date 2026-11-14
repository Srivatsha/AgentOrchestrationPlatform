// File: ProviderKeyStorageNotConfiguredException.cs
// Thrown when an Admin tries to set a provider key but the deployment has neither Vault nor a
// key-encryption key configured. There is deliberately no plaintext fallback: with no safe place to put
// the secret, the write is refused with this category. The same category is used when a Vault-stored key is
// deleted on a host with no Vault configured, so the secret is never orphaned.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when a provider key cannot be stored (or a Vault-stored one removed) because the needed secure storage is not configured.</summary>
public sealed class ProviderKeyStorageNotConfiguredException : Exception
{
    /// <summary>The stable error category surfaced to callers.</summary>
    public const string Category = "KeyStorageNotConfigured";

    /// <summary>Creates the exception.</summary>
    public ProviderKeyStorageNotConfiguredException()
        : base($"{Category}: provider keys cannot be stored because neither Vault nor a key-encryption key (LlmGateway:ProviderKeys:KeyEncryptionKey) is configured.")
    {
    }

    private ProviderKeyStorageNotConfiguredException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception for replacing a Vault-stored key on a host without Vault.</summary>
    /// <returns>The exception, with a value-free message.</returns>
    public static ProviderKeyStorageNotConfiguredException ForVaultReplace() =>
        new($"{Category}: this key is stored in Vault but Vault is not configured on this host, so it cannot be replaced here without orphaning the existing secret.");

    /// <summary>Creates the exception for deleting a Vault-stored key on a host without Vault.</summary>
    /// <returns>The exception, with a value-free message.</returns>
    public static ProviderKeyStorageNotConfiguredException ForVaultDelete() =>
        new($"{Category}: this key is stored in Vault but Vault is not configured on this host, so it cannot be deleted here without orphaning the secret.");
}
