// File: ProviderKeyStorageNotConfiguredException.cs
// Thrown when an Admin tries to set a provider key but the deployment has neither Vault nor a
// key-encryption key configured. There is deliberately no plaintext fallback: with no safe place to put
// the secret, the write is refused with this category.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when a provider key cannot be stored because no secure storage is configured.</summary>
public sealed class ProviderKeyStorageNotConfiguredException : Exception
{
    /// <summary>The stable error category surfaced to callers.</summary>
    public const string Category = "KeyStorageNotConfigured";

    /// <summary>Creates the exception.</summary>
    public ProviderKeyStorageNotConfiguredException()
        : base($"{Category}: provider keys cannot be stored because neither Vault nor a key-encryption key (LlmGateway:ProviderKeys:KeyEncryptionKey) is configured.")
    {
    }
}
