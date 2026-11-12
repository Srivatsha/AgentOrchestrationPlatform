// File: AesGcmProviderKeyCipher.cs
// AES-256-GCM encryption of provider API keys at rest. A fresh random 12-byte nonce is generated for every
// write, the tag is 16 bytes, and the associated data (key id, tenant, project or empty, provider) is
// authenticated but not encrypted, so a ciphertext moved to another row, project, tenant or provider fails
// to decrypt. Plaintext byte buffers are zeroed after use. The key-encryption key is held only in this
// object (a singleton) and is never logged.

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

/// <summary>Encrypts and decrypts provider keys with a configured key-encryption key.</summary>
public sealed class AesGcmProviderKeyCipher : IDisposable
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _kek;

    /// <summary>Creates the cipher.</summary>
    /// <param name="keyEncryptionKey">Exactly 32 bytes; the cipher takes ownership and zeroes them on dispose.</param>
    /// <param name="kekId">The id stored with each ciphertext.</param>
    public AesGcmProviderKeyCipher(byte[] keyEncryptionKey, string kekId)
    {
        if (keyEncryptionKey.Length != 32)
        {
            throw new ArgumentException("The key-encryption key must be 32 bytes.", nameof(keyEncryptionKey));
        }

        _kek = keyEncryptionKey;
        KekId = kekId;
    }

    /// <summary>The id of the configured key-encryption key.</summary>
    public string KekId { get; }

    /// <summary>Encrypts a key for one row.</summary>
    /// <param name="plaintextKey">The provider API key.</param>
    /// <param name="associatedData">The canonical bytes from ProviderKeyAssociatedData.</param>
    /// <returns>Ciphertext, nonce, tag and KEK id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Encode the key to UTF-8 bytes.
    /// 2. Generate a fresh random 12-byte nonce.
    /// 3. AES-GCM encrypt with the associated data, producing ciphertext and a 16-byte tag.
    /// 4. Zero the plaintext buffer.
    /// </remarks>
    public EncryptedProviderKey Encrypt(string plaintextKey, byte[] associatedData)
    {
        var plaintext = Encoding.UTF8.GetBytes(plaintextKey);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagSize];
            using var aes = new AesGcm(_kek, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            return new EncryptedProviderKey(ciphertext, nonce, tag, KekId);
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
    /// <exception cref="ProviderKeyDecryptionException">Wrong key-encryption key id, tampered data, or associated data that does not match the row's scope.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Refuse when the row was written under a different key-encryption key id than the configured one.
    /// 2. AES-GCM decrypt; any authentication failure (wrong scope, tampering) becomes a value-free exception.
    /// 3. Convert to a string and zero the byte buffer.
    /// </remarks>
    public string Decrypt(byte[] ciphertext, byte[] nonce, byte[] tag, string kekId, byte[] associatedData)
    {
        if (!string.Equals(kekId, KekId, StringComparison.Ordinal))
        {
            throw new ProviderKeyDecryptionException();
        }

        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(_kek, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (CryptographicException ex)
        {
            throw new ProviderKeyDecryptionException(ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Zeroes the key-encryption key.</summary>
    public void Dispose() => CryptographicOperations.ZeroMemory(_kek);
}
