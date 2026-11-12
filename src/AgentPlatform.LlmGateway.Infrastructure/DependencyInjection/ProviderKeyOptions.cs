// File: ProviderKeyOptions.cs
// Binds to the "LlmGateway:ProviderKeys" configuration section: the key-encryption key (KEK) that protects
// provider API keys at rest when Vault is not used, plus the cache lifetime of resolved keys.
//
// SECURITY: KeyEncryptionKey is NEVER committed. Supply it through dotnet user-secrets or an environment
// variable (LlmGateway__ProviderKeys__KeyEncryptionKey). It is a base64 string that decodes to exactly 32
// bytes. Validation errors name the setting and the rule, never the value.

using System.Security.Cryptography;

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>Configuration for encrypted-at-rest provider keys and the resolved-key cache.</summary>
public sealed class ProviderKeyOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "LlmGateway:ProviderKeys";

    /// <summary>The largest cache lifetime honoured, in seconds; a larger configured value is clamped to it.</summary>
    public const int MaxCacheSeconds = 30;

    /// <summary>Base64 of exactly 32 random bytes (AES-256). Empty means "no key-encryption key configured".</summary>
    public string KeyEncryptionKey { get; init; } = string.Empty;

    /// <summary>A short name for the key-encryption key, stored with each ciphertext so a rotation can be told apart.</summary>
    public string KeyEncryptionKeyId { get; init; } = "kek-1";

    /// <summary>How long a resolved key may be served from the in-process cache (clamped to 30 seconds).</summary>
    public int CacheSeconds { get; init; } = MaxCacheSeconds;

    /// <summary>Whether a key-encryption key is configured.</summary>
    public bool HasKeyEncryptionKey => !string.IsNullOrWhiteSpace(KeyEncryptionKey);

    /// <summary>The effective cache lifetime, between zero and 30 seconds.</summary>
    public TimeSpan CacheLifetime => TimeSpan.FromSeconds(Math.Clamp(CacheSeconds, 0, MaxCacheSeconds));

    /// <summary>Decodes and validates the key-encryption key; fails fast with a message that never prints the value.</summary>
    /// <returns>The 32 key bytes. The caller owns the array.</returns>
    /// <exception cref="InvalidOperationException">The value is not base64, or does not decode to 32 bytes, or the key id is unusable.</exception>
    public byte[] DecodeKeyEncryptionKey()
    {
        if (string.IsNullOrWhiteSpace(KeyEncryptionKeyId) || KeyEncryptionKeyId.Length > 50)
        {
            throw new InvalidOperationException($"{SectionName}:KeyEncryptionKeyId must be 1 to 50 characters.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(KeyEncryptionKey);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{SectionName}:KeyEncryptionKey is not valid base64. It must be the base64 of exactly 32 random bytes.");
        }

        if (bytes.Length != 32)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new InvalidOperationException($"{SectionName}:KeyEncryptionKey must decode to exactly 32 bytes (AES-256).");
        }

        return bytes;
    }
}
