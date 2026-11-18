// File: EnvelopeCrypto.cs
// Envelope encryption of artifacts (build-connector-framework Q5, C38): a random 256-bit data key per artifact encrypts the content
// once with AES-256-GCM (random 96-bit nonce); the data key is sealed (wrapped) with the active key-encryption key (KEK), also AES-GCM,
// under the same AAD. The AAD binds the ciphertext to its tenant, project, run and artifact:
//   "artifact:v1|" + tenantId + "|" + (projectId or "none") + "|" + runId + "|" + artifactId     (GUIDs, "D" format, lower case)
// so a ciphertext moved under another artifact's key or row fails to decrypt. The stored ciphertext is cipher || 16-byte tag; its
// SHA-256 is kept in the row and checked first. No key material is in an object name. This class holds no I/O and no state beyond the ring.

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.Artifacts.Domain;

namespace AgentPlatform.Artifacts.Application.Crypto;

/// <summary>The key-encryption keys a host holds and the id of the active one (new writes use it; old ones stay decrypt-only).</summary>
public sealed class KeyRing
{
    /// <summary>One immutable snapshot of the ring; replaced as a whole so a reader never sees a new active id with the old keys.</summary>
    private sealed record State(Dictionary<string, byte[]> Keys, string ActiveId);

    private volatile State _state;

    private KeyRing(Dictionary<string, byte[]> keys, string activeId)
    {
        _state = new State(keys, activeId);
    }

    /// <summary>The id of the key new writes use.</summary>
    public string ActiveKekId => _state.ActiveId;

    /// <summary>The ids this host holds (never the keys).</summary>
    public IReadOnlyCollection<string> KekIds => _state.Keys.Keys;

    /// <summary>
    /// Atomically replaces this ring's keys and active id with another validated ring's (build-vault-secrets: a rotated key version is
    /// picked up without a restart; the old ids stay in the new ring so existing ciphertext still decrypts).
    /// </summary>
    /// <param name="other">A ring built by <see cref="Create"/>; its snapshot is adopted.</param>
    public void ReplaceWith(KeyRing other) => _state = other._state;

    /// <summary>Builds a validated ring.</summary>
    /// <param name="base64Keys">KEK id to base64 text: each exactly 32 bytes and not all zero.</param>
    /// <param name="activeId">The active KEK id; must be in <paramref name="base64Keys"/>.</param>
    /// <returns>The ring.</returns>
    /// <exception cref="InvalidOperationException">When there is no valid active key (a host refuses to start on this). The message never holds key text.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Require an id of 1 to 100 letters, digits, dot, underscore or hyphen for every entry.
    /// 2. Decode base64; require exactly 32 bytes and not all zero (a 16-byte or zero key is refused).
    /// 3. Require the active id to be present.
    /// </remarks>
    public static KeyRing Create(IReadOnlyDictionary<string, string?> base64Keys, string? activeId)
    {
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, text) in base64Keys)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (id.Length is < 1 or > 100 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                throw new InvalidOperationException("Artifacts:Encryption:KeyEncryptionKeys has an invalid key id.");
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException($"Artifacts:Encryption key '{id}' is not valid base64.");
            }

            if (bytes.Length != 32 || bytes.All(b => b == 0))
            {
                throw new InvalidOperationException($"Artifacts:Encryption key '{id}' must be exactly 32 random bytes (not all zero).");
            }

            keys[id] = bytes;
        }

        if (string.IsNullOrWhiteSpace(activeId) || !keys.ContainsKey(activeId))
        {
            throw new InvalidOperationException("Artifacts:Encryption:ActiveKeyEncryptionKeyId is missing or names no valid key; the host refuses to start.");
        }

        return new KeyRing(keys, activeId);
    }

    /// <summary>Gets a key by id.</summary>
    /// <param name="kekId">The id.</param>
    /// <returns>The 32 key bytes, or null when this host does not hold it.</returns>
    internal byte[]? Find(string kekId) => _state.Keys.TryGetValue(kekId, out var key) ? key : null;

    /// <summary>Gets the active id and its key from ONE snapshot (a concurrent replacement can not pair a new id with an old key).</summary>
    /// <returns>The active id and its 32 key bytes.</returns>
    internal (string Id, byte[] Key) Active()
    {
        var state = _state;
        return (state.ActiveId, state.Keys[state.ActiveId]);
    }
}

/// <summary>The sealed output of one encryption.</summary>
/// <param name="Ciphertext">cipher || tag, what the backend stores.</param>
/// <param name="Crypto">What the metadata row stores beside it.</param>
public sealed record EncryptedArtifact(byte[] Ciphertext, ArtifactCrypto Crypto);

/// <summary>AES-256-GCM envelope encryption with AAD binding.</summary>
public static class EnvelopeCrypto
{
    private const int TagSize = 16;
    private const int NonceSize = 12;

    /// <summary>The AAD string of an artifact (C38).</summary>
    /// <param name="tenantId">Tenant.</param>
    /// <param name="projectId">Project or null.</param>
    /// <param name="runId">Run.</param>
    /// <param name="artifactId">Artifact.</param>
    /// <returns>The UTF-8 AAD bytes.</returns>
    public static byte[] Aad(Guid tenantId, Guid? projectId, Guid runId, Guid artifactId) =>
        Encoding.UTF8.GetBytes($"artifact:v1|{tenantId:D}|{(projectId is { } p ? p.ToString("D") : "none")}|{runId:D}|{artifactId:D}");

    /// <summary>Encrypts plaintext under a fresh data key and wraps the key with the active KEK.</summary>
    /// <param name="ring">The key ring.</param>
    /// <param name="aad">The AAD from <see cref="Aad"/>.</param>
    /// <param name="plaintext">The document bytes.</param>
    /// <returns>The ciphertext and the row parameters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Draw a 32-byte data key and a 12-byte content nonce from the OS random source.
    /// 2. Encrypt the content with AES-GCM under the data key and the AAD; append the tag.
    /// 3. Wrap the data key with the active KEK (fresh nonce, same AAD).
    /// 4. Hash the stored ciphertext (SHA-256, lower-case hex).
    /// </remarks>
    public static EncryptedArtifact Encrypt(KeyRing ring, byte[] aad, byte[] plaintext)
    {
        var dek = RandomNumberGenerator.GetBytes(32);
        try
        {
            var contentNonce = RandomNumberGenerator.GetBytes(NonceSize);
            var stored = new byte[plaintext.Length + TagSize];
            using (var gcm = new AesGcm(dek, TagSize))
            {
                gcm.Encrypt(contentNonce, plaintext, stored.AsSpan(0, plaintext.Length), stored.AsSpan(plaintext.Length, TagSize), aad);
            }

            var (activeId, kek) = ring.Active();
            var dekNonce = RandomNumberGenerator.GetBytes(NonceSize);
            var wrapped = Wrap(kek, dekNonce, dek, aad);
            return new EncryptedArtifact(stored, new ArtifactCrypto(activeId, wrapped, dekNonce, contentNonce, Sha256Hex(stored)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    /// <summary>Verifies and decrypts a stored artifact.</summary>
    /// <param name="ring">The key ring.</param>
    /// <param name="aad">The AAD rebuilt from the row's own ids.</param>
    /// <param name="crypto">The row parameters.</param>
    /// <param name="stored">The ciphertext read from the backend.</param>
    /// <returns>The plaintext.</returns>
    /// <exception cref="ArtifactException">KeyMissing when the KEK is not held; Integrity on a hash, tag or AAD failure.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Compare the SHA-256 of the stored bytes with the row (constant time); a mismatch is Integrity.
    /// 2. Find the KEK named by the row; absent is KeyMissing (never a fallback, never plaintext).
    /// 3. Unwrap the data key (AAD-bound), then decrypt the content (AAD-bound); any tag failure is Integrity and nothing is returned.
    /// </remarks>
    public static byte[] Decrypt(KeyRing ring, byte[] aad, ArtifactCrypto crypto, byte[] stored)
    {
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sha256Hex(stored)), Encoding.ASCII.GetBytes(crypto.CiphertextSha256)))
        {
            throw new ArtifactException(ArtifactErrorCodes.Integrity);
        }

        var dek = Unwrap(ring, aad, crypto);
        try
        {
            if (stored.Length < TagSize)
            {
                throw new ArtifactException(ArtifactErrorCodes.Integrity);
            }

            var plaintext = new byte[stored.Length - TagSize];
            try
            {
                using var gcm = new AesGcm(dek, TagSize);
                gcm.Decrypt(crypto.ContentNonce, stored.AsSpan(0, plaintext.Length), stored.AsSpan(plaintext.Length, TagSize), plaintext, aad);
            }
            catch (CryptographicException)
            {
                throw new ArtifactException(ArtifactErrorCodes.Integrity);
            }

            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    /// <summary>Re-wraps a row's data key with the active KEK (no object is read or rewritten).</summary>
    /// <param name="ring">The key ring (must hold the row's current KEK and the active KEK).</param>
    /// <param name="aad">The AAD rebuilt from the row's ids.</param>
    /// <param name="crypto">The current parameters.</param>
    /// <returns>The same parameters with KekId, WrappedDek and DekNonce replaced.</returns>
    /// <exception cref="ArtifactException">KeyMissing or Integrity when the current wrap cannot be opened.</exception>
    public static ArtifactCrypto Rewrap(KeyRing ring, byte[] aad, ArtifactCrypto crypto)
    {
        var dek = Unwrap(ring, aad, crypto);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var (activeId, activeKek) = ring.Active();
            return crypto with { KekId = activeId, WrappedDek = Wrap(activeKek, nonce, dek, aad), DekNonce = nonce };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    /// <summary>Lower-case hex SHA-256.</summary>
    /// <param name="data">The bytes.</param>
    /// <returns>64 hex characters.</returns>
    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static byte[] Wrap(byte[] kek, byte[] nonce, byte[] dek, byte[] aad)
    {
        var wrapped = new byte[dek.Length + TagSize];
        using var gcm = new AesGcm(kek, TagSize);
        gcm.Encrypt(nonce, dek, wrapped.AsSpan(0, dek.Length), wrapped.AsSpan(dek.Length, TagSize), aad);
        return wrapped;
    }

    private static byte[] Unwrap(KeyRing ring, byte[] aad, ArtifactCrypto crypto)
    {
        var kek = ring.Find(crypto.KekId) ?? throw new ArtifactException(ArtifactErrorCodes.KeyMissing);
        if (crypto.WrappedDek.Length != 48)
        {
            throw new ArtifactException(ArtifactErrorCodes.Integrity);
        }

        var dek = new byte[32];
        try
        {
            using var gcm = new AesGcm(kek, TagSize);
            gcm.Decrypt(crypto.DekNonce, crypto.WrappedDek.AsSpan(0, 32), crypto.WrappedDek.AsSpan(32, TagSize), dek, aad);
            return dek;
        }
        catch (CryptographicException)
        {
            throw new ArtifactException(ArtifactErrorCodes.Integrity);
        }
    }
}
