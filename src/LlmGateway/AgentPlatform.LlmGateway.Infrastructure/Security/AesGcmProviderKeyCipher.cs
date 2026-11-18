// File: AesGcmProviderKeyCipher.cs
// AES-256-GCM encryption of provider API keys at rest. A fresh random 12-byte nonce is generated for every
// write, the tag is 16 bytes, and the associated data (key id, tenant, project or empty, provider) is
// authenticated but not encrypted, so a ciphertext moved to another row, project, tenant or provider fails
// to decrypt. Plaintext byte buffers are zeroed after use. The key-encryption keys are held only in this
// object (a singleton) and are never logged.
//
// Key ring: the cipher holds one or more key-encryption keys by id. It ENCRYPTS only with the active key and
// DECRYPTS with the key named by the row's KekId, which is what lets a rotation re-encrypt rows one at a time
// while both the old and the new key are configured. A KekId the ring does not hold fails like any other
// decryption failure (value-free ProviderKeyDecryptionException); nothing falls back to another key.

using System.Security.Cryptography;
using System.Text;

using AgentPlatform.LlmGateway.Domain.Exceptions;

namespace AgentPlatform.LlmGateway.Infrastructure.Security;

/// <summary>The output of one encryption.</summary>
/// <param name="Ciphertext">The encrypted key.</param>
/// <param name="Nonce">The 12-byte random nonce.</param>
/// <param name="Tag">The 16-byte authentication tag.</param>
/// <param name="KekId">The id of the key-encryption key that produced it.</param>
public sealed record EncryptedProviderKey(byte[] Ciphertext, byte[] Nonce, byte[] Tag, string KekId);

/// <summary>Encrypts and decrypts provider keys with a configured ring of key-encryption keys.</summary>
public sealed class AesGcmProviderKeyCipher : IDisposable
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>One immutable snapshot of the ring, replaced as a whole on rotation so a call never pairs a new active id with old keys.</summary>
    private sealed record Ring(Dictionary<string, byte[]> Keys, string ActiveId);

    private volatile Ring _ring;

    /// <summary>Creates a cipher with a single key-encryption key (a one-element ring).</summary>
    /// <param name="keyEncryptionKey">Exactly 32 bytes; the cipher takes ownership and zeroes them on dispose.</param>
    /// <param name="kekId">The id stored with each ciphertext.</param>
    public AesGcmProviderKeyCipher(byte[] keyEncryptionKey, string kekId)
        : this(new Dictionary<string, byte[]>(StringComparer.Ordinal) { [kekId] = keyEncryptionKey }, kekId)
    {
    }

    /// <summary>Creates a cipher over a key ring.</summary>
    /// <param name="keys">Key-encryption keys by id, each exactly 32 bytes; the cipher takes ownership and zeroes them on dispose.</param>
    /// <param name="activeKekId">The id of the key used to encrypt; must be in <paramref name="keys"/>.</param>
    /// <exception cref="ArgumentException">A key is not 32 bytes or the active id is not in the ring (value-free message).</exception>
    public AesGcmProviderKeyCipher(IReadOnlyDictionary<string, byte[]> keys, string activeKekId)
    {
        foreach (var key in keys.Values)
        {
            if (key.Length != 32)
            {
                throw new ArgumentException("A key-encryption key must be 32 bytes.", nameof(keys));
            }
        }

        if (!keys.ContainsKey(activeKekId))
        {
            throw new ArgumentException("The active key-encryption key id is not in the key ring.", nameof(activeKekId));
        }

        _ring = new Ring(new Dictionary<string, byte[]>(keys, StringComparer.Ordinal), activeKekId);
    }

    /// <summary>The id of the active key-encryption key (the one new ciphertext is written under).</summary>
    public string KekId => _ring.ActiveId;

    /// <summary>The ids of every key-encryption key this cipher can decrypt with.</summary>
    public IReadOnlyCollection<string> KnownKekIds => _ring.Keys.Keys;

    /// <summary>
    /// Replaces the key ring in place (build-vault-secrets rotation): new writes use the new active key, and rows written under any id the new
    /// ring still holds keep decrypting. Previous key buffers are released to the garbage collector, not zeroed, because a concurrent call may still use them.
    /// </summary>
    /// <param name="keys">Key-encryption keys by id, each exactly 32 bytes; the cipher takes ownership.</param>
    /// <param name="activeKekId">The id of the key used to encrypt; must be in <paramref name="keys"/>.</param>
    /// <exception cref="ArgumentException">A key is not 32 bytes or the active id is not in the ring (value-free message).</exception>
    public void ReplaceRing(IReadOnlyDictionary<string, byte[]> keys, string activeKekId)
    {
        if (keys.Values.Any(k => k.Length != 32) || !keys.ContainsKey(activeKekId))
        {
            throw new ArgumentException("The replacement key ring is not valid.", nameof(keys));
        }

        _ring = new Ring(new Dictionary<string, byte[]>(keys, StringComparer.Ordinal), activeKekId);
    }

    /// <summary>Encrypts a key for one row with the active key-encryption key.</summary>
    /// <param name="plaintextKey">The provider API key.</param>
    /// <param name="associatedData">The canonical bytes from ProviderKeyAssociatedData.</param>
    /// <returns>Ciphertext, nonce, tag and KEK id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Encode the key to UTF-8 bytes.
    /// 2. Encrypt the bytes under the active key (see <see cref="EncryptBytes"/>).
    /// 3. Zero the plaintext buffer.
    /// </remarks>
    public EncryptedProviderKey Encrypt(string plaintextKey, byte[] associatedData)
    {
        var plaintext = Encoding.UTF8.GetBytes(plaintextKey);
        try
        {
            return EncryptBytes(plaintext, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Decrypts a stored key, authenticating the associated data.</summary>
    /// <param name="ciphertext">The stored ciphertext.</param>
    /// <param name="nonce">The stored nonce.</param>
    /// <param name="tag">The stored tag.</param>
    /// <param name="kekId">The key-encryption key id stored with the row.</param>
    /// <param name="associatedData">The canonical bytes rebuilt from the row's own identity columns.</param>
    /// <returns>The plaintext key. The intermediate byte buffer is zeroed.</returns>
    /// <exception cref="ProviderKeyDecryptionException">Unknown key-encryption key id, wrong material, tampered data, or associated data that does not match the row's scope.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Decrypt into a byte buffer with the key the row names (see <see cref="DecryptBytes"/>).
    /// 2. Convert to a string and zero the byte buffer.
    /// </remarks>
    public string Decrypt(byte[] ciphertext, byte[] nonce, byte[] tag, string kekId, byte[] associatedData)
    {
        var plaintext = DecryptBytes(ciphertext, nonce, tag, kekId, associatedData);
        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Re-encrypts a stored key under the active key without ever producing a string.</summary>
    /// <param name="ciphertext">The stored ciphertext.</param>
    /// <param name="nonce">The stored nonce.</param>
    /// <param name="tag">The stored tag.</param>
    /// <param name="kekId">The key-encryption key id stored with the row.</param>
    /// <param name="associatedData">The row's associated data (rebuilt from its own columns); the new ciphertext uses the same bytes.</param>
    /// <returns>A new ciphertext, a fresh nonce, a new tag and the active key id.</returns>
    /// <exception cref="ProviderKeyDecryptionException">The old ciphertext cannot be authenticated.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Decrypt with the key the row names, authenticating the associated data.
    /// 2. Encrypt the same plaintext bytes under the active key with a fresh nonce and the same associated data.
    /// 3. Zero the plaintext buffer in all cases.
    /// </remarks>
    public EncryptedProviderKey Reencrypt(byte[] ciphertext, byte[] nonce, byte[] tag, string kekId, byte[] associatedData)
    {
        var plaintext = DecryptBytes(ciphertext, nonce, tag, kekId, associatedData);
        try
        {
            return EncryptBytes(plaintext, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Zeroes every key-encryption key.</summary>
    public void Dispose()
    {
        foreach (var key in _ring.Keys.Values)
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>AES-GCM encrypts plaintext bytes under the active key with a fresh nonce.</summary>
    private EncryptedProviderKey EncryptBytes(byte[] plaintext, byte[] associatedData)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        var ring = _ring;
        using var aes = new AesGcm(ring.Keys[ring.ActiveId], TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        return new EncryptedProviderKey(ciphertext, nonce, tag, ring.ActiveId);
    }

    /// <summary>AES-GCM decrypts into a new buffer (the caller zeroes it) with the key the row names.</summary>
    private byte[] DecryptBytes(byte[] ciphertext, byte[] nonce, byte[] tag, string kekId, byte[] associatedData)
    {
        if (!_ring.Keys.TryGetValue(kekId, out var kek))
        {
            throw new ProviderKeyDecryptionException();
        }

        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(kek, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new ProviderKeyDecryptionException(ex);
        }
        catch (ArgumentException ex)
        {
            // A nonce or tag of the wrong length (a damaged row) is a decryption failure too, never a different category.
            CryptographicOperations.ZeroMemory(plaintext);
            throw new ProviderKeyDecryptionException(ex);
        }
    }
}
