// File: ProviderKeyOptions.cs
// Binds to the "LlmGateway:ProviderKeys" configuration section: the key-encryption keys (KEKs) that protect
// provider API keys at rest when Vault is not used, plus the cache lifetime of resolved keys.
//
// Two shapes, never both: the single-key shorthand (KeyEncryptionKey + KeyEncryptionKeyId, a one-element key ring) and
// the key ring (KeyEncryptionKeys: [{Id, Key}] + ActiveKeyEncryptionKeyId) used for a rolling rotation: new keys are
// encrypted only with the ACTIVE key, and every key in the ring can still decrypt rows written under it.
//
// SECURITY: key material is NEVER committed. Supply it through dotnet user-secrets or an environment variable
// (LlmGateway__ProviderKeys__KeyEncryptionKeys__0__Key). Each key is a base64 string that decodes to exactly 32 bytes.
// Validation errors name the setting (and the entry's position), never a key value or its encoding.

using System.Security.Cryptography;

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>One entry of the key-encryption key ring.</summary>
public sealed class KeyEncryptionKeyEntry
{
    /// <summary>The id stored with each ciphertext written under this key (1 to 50 characters).</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Base64 of exactly 32 random bytes.</summary>
    public string Key { get; init; } = string.Empty;
}

/// <summary>The validated, decoded key ring. The caller (the cipher) owns the byte arrays.</summary>
/// <param name="Keys">Decoded 32-byte keys by id (ordinal).</param>
/// <param name="ActiveId">The id used to encrypt new and re-encrypted keys.</param>
public sealed record ProviderKeyRing(IReadOnlyDictionary<string, byte[]> Keys, string ActiveId);

/// <summary>Configuration for encrypted-at-rest provider keys and the resolved-key cache.</summary>
public sealed class ProviderKeyOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "LlmGateway:ProviderKeys";

    /// <summary>The largest cache lifetime honoured, in seconds; a larger configured value is clamped to it.</summary>
    public const int MaxCacheSeconds = 30;

    /// <summary>The longest allowed key id (the KekId column holds 50 characters).</summary>
    public const int MaxKeyIdLength = 50;

    /// <summary>Shorthand: base64 of exactly 32 random bytes (AES-256). Empty means "not used".</summary>
    public string KeyEncryptionKey { get; init; } = string.Empty;

    /// <summary>Shorthand: a short name for the single key-encryption key, stored with each ciphertext.</summary>
    public string KeyEncryptionKeyId { get; init; } = "kek-1";

    /// <summary>The key ring for rolling rotation; use instead of the shorthand, never together with it.</summary>
    public List<KeyEncryptionKeyEntry> KeyEncryptionKeys { get; init; } = new();

    /// <summary>The id in <see cref="KeyEncryptionKeys"/> used to encrypt; required when the ring has more than one key.</summary>
    public string ActiveKeyEncryptionKeyId { get; init; } = string.Empty;

    /// <summary>How long a resolved key may be served from the in-process cache (clamped to 30 seconds).</summary>
    public int CacheSeconds { get; init; } = MaxCacheSeconds;

    /// <summary>Whether any key-encryption key is configured (shorthand or ring).</summary>
    public bool HasKeyEncryptionKey => !string.IsNullOrWhiteSpace(KeyEncryptionKey) || KeyEncryptionKeys.Count > 0;

    /// <summary>The effective cache lifetime, between zero and 30 seconds.</summary>
    public TimeSpan CacheLifetime => TimeSpan.FromSeconds(Math.Clamp(CacheSeconds, 0, MaxCacheSeconds));

    /// <summary>Decodes and validates the shorthand key-encryption key; fails fast with a message that never prints the value.</summary>
    /// <returns>The 32 key bytes. The caller owns the array.</returns>
    /// <exception cref="InvalidOperationException">The value is not base64, or does not decode to 32 bytes, or the key id is unusable.</exception>
    public byte[] DecodeKeyEncryptionKey()
    {
        if (string.IsNullOrWhiteSpace(KeyEncryptionKeyId) || KeyEncryptionKeyId.Length > MaxKeyIdLength)
        {
            throw new InvalidOperationException($"{SectionName}:KeyEncryptionKeyId must be 1 to {MaxKeyIdLength} characters.");
        }

        return DecodeKey(KeyEncryptionKey, $"{SectionName}:KeyEncryptionKey");
    }

    /// <summary>Builds and validates the key ring from the shorthand or the list.</summary>
    /// <returns>The decoded ring, or null when no key-encryption key is configured. The caller owns the arrays.</returns>
    /// <exception cref="InvalidOperationException">Any rule is broken (value-free message; key bytes already decoded are zeroed).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Nothing configured: null. Shorthand and list both configured: refuse (ambiguous).
    /// 2. Shorthand: a one-element ring, active = its id.
    /// 3. List: each id is 1 to 50 characters and unique (ordinal); each key decodes to exactly 32 bytes; no two ids share the same material.
    /// 4. The active id must be set (a one-key ring may omit it) and present in the ring.
    /// 5. On any failure, zero every array decoded so far and throw with the setting name and entry position only.
    /// </remarks>
    public ProviderKeyRing? BuildKeyRing()
    {
        var hasShorthand = !string.IsNullOrWhiteSpace(KeyEncryptionKey);
        if (!hasShorthand && KeyEncryptionKeys.Count == 0)
        {
            return null;
        }

        if (hasShorthand && KeyEncryptionKeys.Count > 0)
        {
            throw new InvalidOperationException($"{SectionName}: configure either KeyEncryptionKeys (with ActiveKeyEncryptionKeyId) or the single KeyEncryptionKey, not both.");
        }

        if (hasShorthand)
        {
            var single = DecodeKeyEncryptionKey();
            return new ProviderKeyRing(new Dictionary<string, byte[]>(StringComparer.Ordinal) { [KeyEncryptionKeyId] = single }, KeyEncryptionKeyId);
        }

        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            for (var i = 0; i < KeyEncryptionKeys.Count; i++)
            {
                var entry = KeyEncryptionKeys[i];
                if (string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Length > MaxKeyIdLength)
                {
                    throw new InvalidOperationException($"{SectionName}:KeyEncryptionKeys[{i}]:Id must be 1 to {MaxKeyIdLength} characters.");
                }

                if (keys.ContainsKey(entry.Id))
                {
                    throw new InvalidOperationException($"{SectionName}:KeyEncryptionKeys[{i}]:Id duplicates an earlier entry's id.");
                }

                var bytes = DecodeKey(entry.Key, $"{SectionName}:KeyEncryptionKeys[{i}]:Key");
                foreach (var existing in keys.Values)
                {
                    if (CryptographicOperations.FixedTimeEquals(existing, bytes))
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                        throw new InvalidOperationException($"{SectionName}:KeyEncryptionKeys[{i}]:Key has the same key material as an earlier entry; each id needs its own key.");
                    }
                }

                keys[entry.Id] = bytes;
            }

            var active = ActiveKeyEncryptionKeyId;
            if (string.IsNullOrWhiteSpace(active) && keys.Count == 1)
            {
                active = keys.Keys.Single();
            }

            if (string.IsNullOrWhiteSpace(active))
            {
                throw new InvalidOperationException($"{SectionName}:ActiveKeyEncryptionKeyId is required when more than one key-encryption key is configured.");
            }

            if (!keys.ContainsKey(active))
            {
                throw new InvalidOperationException($"{SectionName}:ActiveKeyEncryptionKeyId does not match any id in KeyEncryptionKeys.");
            }

            return new ProviderKeyRing(keys, active);
        }
        catch
        {
            foreach (var bytes in keys.Values)
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            throw;
        }
    }

    /// <summary>Decodes one base64 key and checks it is exactly 32 bytes.</summary>
    private static byte[] DecodeKey(string value, string settingName)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{settingName} is not valid base64. It must be the base64 of exactly 32 random bytes.");
        }

        if (bytes.Length != 32)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new InvalidOperationException($"{settingName} must decode to exactly 32 bytes (AES-256).");
        }

        return bytes;
    }
}
