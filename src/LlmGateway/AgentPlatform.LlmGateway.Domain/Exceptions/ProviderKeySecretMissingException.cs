// File: ProviderKeySecretMissingException.cs
// Thrown when a provider-key ROW exists but the secret it points at cannot be found (Vault returned no secret for the
// row's path). It is deliberately NOT the "no key set" category: the slot is configured, so resolution must stop with an
// error instead of falling back to the tenant default key (a silent downgrade of the key's scope). The message carries
// no key material, path or id.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when a configured provider-key slot has no readable secret behind it.</summary>
public sealed class ProviderKeySecretMissingException : Exception
{
    /// <summary>The stable error category.</summary>
    public const string Category = "ProviderKeySecretUnavailable";

    /// <summary>Creates the exception (value-free message).</summary>
    public ProviderKeySecretMissingException()
        : base($"{Category}: a provider key is configured for this scope but its stored secret could not be found; the call was refused (no fallback to another key).")
    {
    }
}
