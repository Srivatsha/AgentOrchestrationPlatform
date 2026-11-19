// File: SecretKeyRing.cs
// The key ring wire format stored in a vault, the same for every adapter:
//   {"active":"<id>","keys":{"<id>":"<base64 of 32 bytes>"}}
// plus the optional rotation metadata (see VersionedKeySet.cs): "generation", "rotatedAt", "retired", "createdAt". A ring without them is generation 0.
// Adapters never parse it; this class does, and validates it (32-byte non-zero keys, id of 1 to 100 safe characters, the active id present).
// ToString() and the exposed members never show key material or key ids (ids only through KeyIds for the consumer that must pick a key).

using AgentPlatform.Secrets.Domain;
using System.Security.Cryptography;

namespace AgentPlatform.Secrets.Application;

/// <summary>An immutable, validated ring of 256-bit keys with one active id (new writes use it; the others stay for decryption).</summary>
public sealed class SecretKeyRing : IVersionedKeySet
{
    private readonly Dictionary<string, byte[]> _keys;
    private readonly KeySetEnvelope _envelope;

    private SecretKeyRing(Dictionary<string, byte[]> keys, KeySetEnvelope envelope, string version)
    {
        _keys = keys;
        _envelope = envelope;
        ActiveId = envelope.ActiveId;
        Version = version;
    }

    /// <summary>Gets the id of the key new writes use.</summary>
    public string ActiveId { get; }

    /// <summary>Gets the vault version label of the secret this ring was parsed from.</summary>
    public string Version { get; }

    /// <summary>Gets every key id in the ring.</summary>
    public IReadOnlyCollection<string> KeyIds => _keys.Keys;

    /// <inheritdoc/>
    public int Generation => _envelope.Generation;

    /// <inheritdoc/>
    public DateTimeOffset? RotatedAt => _envelope.RotatedAt;

    /// <inheritdoc/>
    public IReadOnlyCollection<string> Retired => _envelope.Retired;

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, DateTimeOffset> CreatedAt => _envelope.CreatedAt;

    /// <summary>Gets a copy of one key.</summary>
    /// <param name="id">The key id.</param>
    /// <returns>A copy of the 32 key bytes, or null when the ring does not hold it.</returns>
    public byte[]? GetKey(string id) => _keys.TryGetValue(id, out var key) ? (byte[])key.Clone() : null;

    /// <inheritdoc/>
    public bool HasSameMaterial(IVersionedKeySet other, string id) =>
        other is SecretKeyRing ring && _keys.TryGetValue(id, out var mine) && ring._keys.TryGetValue(id, out var theirs)
        && CryptographicOperations.FixedTimeEquals(mine, theirs);

    /// <summary>Gets the keys as base64 text by id (for consumers whose own ring type is built from text).</summary>
    /// <returns>A new dictionary; the caller must not log it.</returns>
    public Dictionary<string, string?> ToBase64Map() =>
        _keys.ToDictionary(k => k.Key, k => (string?)Convert.ToBase64String(k.Value), StringComparer.Ordinal);

    /// <summary>Gets a copy of every key by id (for consumers that hold raw bytes; they own and zero the copies).</summary>
    /// <returns>A new dictionary of copies.</returns>
    public Dictionary<string, byte[]> ToByteMap() =>
        _keys.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone(), StringComparer.Ordinal);

    /// <summary>Returns a redacted marker with only the key count.</summary>
    /// <returns>Never key material or ids.</returns>
    public override string ToString() => $"[redacted key ring, {_keys.Count} keys]";

    /// <summary>Parses and validates a stored ring.</summary>
    /// <param name="json">The stored JSON text.</param>
    /// <param name="version">The vault version label of the source.</param>
    /// <param name="allowLegacySingleKey">True to also accept a plain base64 key of 32 bytes or more (the pre-ring user-token key) as a one-key ring with id "legacy".</param>
    /// <returns>The ring.</returns>
    /// <exception cref="SecretConfigurationException">The text is not a valid ring (the message never echoes any of it).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Parse the envelope (a plain base64 value becomes the legacy one-key ring when allowed).
    /// 2. For every key: base64 of exactly 32 bytes, not all zero.
    /// </remarks>
    public static SecretKeyRing Parse(string json, string version, bool allowLegacySingleKey = false)
    {
        var legacyPlain = allowLegacySingleKey && !json.TrimStart().StartsWith('{');
        var envelope = legacyPlain ? KeySetEnvelope.Legacy(json) : KeySetEnvelope.TryParse(json);
        if (envelope is null)
        {
            throw Invalid();
        }

        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, text) in envelope.Keys)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                throw Invalid();
            }

            // A ring key is exactly 32 bytes. The pre-ring plain signing key was any HMAC key of 32 bytes or more, so the legacy form keeps that range.
            if ((legacyPlain ? bytes.Length < 32 : bytes.Length != 32) || bytes.All(b => b == 0))
            {
                throw Invalid();
            }

            keys[id] = bytes;
        }

        return new SecretKeyRing(keys, envelope, version);
    }

    /// <summary>Serialises a ring in the wire format (used by tests and operator tooling).</summary>
    /// <param name="base64Keys">Key id to base64 text.</param>
    /// <param name="activeId">The active id.</param>
    /// <param name="generation">The rotation generation, or null to leave it out (generation 0).</param>
    /// <param name="retired">Ids announced as retired, or null.</param>
    /// <param name="createdAt">Creation times by id, or null.</param>
    /// <param name="rotatedAt">The rotation time, or null.</param>
    /// <returns>The JSON text.</returns>
    public static string ToJson(
        IReadOnlyDictionary<string, string?> base64Keys,
        string activeId,
        int? generation = null,
        IEnumerable<string>? retired = null,
        IReadOnlyDictionary<string, DateTimeOffset>? createdAt = null,
        DateTimeOffset? rotatedAt = null) =>
        KeySetEnvelope.ToJson(activeId, base64Keys, generation, rotatedAt, retired, createdAt);

    private static SecretConfigurationException Invalid() =>
        new("A stored key ring is not valid: expected {\"active\":id,\"keys\":{id:base64 of 32 non-zero bytes}} with the active id present.");
}

/// <summary>An immutable, validated set of PEM keys (the Runner's signing key pairs, or the Platform API's public keys) with one active id.</summary>
public sealed class SecretPemKeySet : IVersionedKeySet
{
    private readonly Dictionary<string, string> _keys;
    private readonly KeySetEnvelope _envelope;

    private SecretPemKeySet(Dictionary<string, string> keys, KeySetEnvelope envelope, string version)
    {
        _keys = keys;
        _envelope = envelope;
        ActiveId = envelope.ActiveId;
        Version = version;
    }

    /// <inheritdoc/>
    public string ActiveId { get; }

    /// <inheritdoc/>
    public string Version { get; }

    /// <inheritdoc/>
    public IReadOnlyCollection<string> KeyIds => _keys.Keys;

    /// <inheritdoc/>
    public int Generation => _envelope.Generation;

    /// <inheritdoc/>
    public DateTimeOffset? RotatedAt => _envelope.RotatedAt;

    /// <inheritdoc/>
    public IReadOnlyCollection<string> Retired => _envelope.Retired;

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, DateTimeOffset> CreatedAt => _envelope.CreatedAt;

    /// <summary>Gets the PEM text of one key.</summary>
    /// <param name="id">The key id.</param>
    /// <returns>The PEM, or null when the set does not hold the id. The caller must not log it.</returns>
    public string? GetPem(string id) => _keys.TryGetValue(id, out var pem) ? pem : null;

    /// <summary>Gets the PEM text of every key by id.</summary>
    /// <returns>A new dictionary; the caller must not log it.</returns>
    public Dictionary<string, string> ToPemMap() => new(_keys, StringComparer.Ordinal);

    /// <inheritdoc/>
    public bool HasSameMaterial(IVersionedKeySet other, string id) =>
        other is SecretPemKeySet set && _keys.TryGetValue(id, out var mine) && set._keys.TryGetValue(id, out var theirs)
        && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(mine), System.Text.Encoding.UTF8.GetBytes(theirs));

    /// <summary>Returns a redacted marker with only the key count.</summary>
    /// <returns>Never key material or ids.</returns>
    public override string ToString() => $"[redacted pem key set, {_keys.Count} keys]";

    /// <summary>Parses and validates a stored set; a plain PEM (the pre-set single value) is accepted as a one-key set with id "legacy".</summary>
    /// <param name="text">The stored text.</param>
    /// <param name="version">The vault version label of the source.</param>
    /// <returns>The set.</returns>
    /// <exception cref="SecretConfigurationException">The text is not a valid set (the message never echoes any of it).</exception>
    /// <remarks>
    /// Steps:
    /// 1. A text not starting with '{' is one legacy PEM; otherwise parse the envelope.
    /// 2. Every key must look like PEM text (a BEGIN line); the cryptographic check is the consumer's, which imports the key.
    /// </remarks>
    public static SecretPemKeySet Parse(string text, string version)
    {
        var envelope = text.TrimStart().StartsWith('{') ? KeySetEnvelope.TryParse(text) : KeySetEnvelope.Legacy(text);
        if (envelope is null || envelope.Keys.Values.Any(k => !k.Contains("-----BEGIN ", StringComparison.Ordinal)))
        {
            throw new SecretConfigurationException("A stored PEM key set is not valid: expected {\"active\":id,\"keys\":{id:PEM text}} with the active id present, or one PEM.");
        }

        return new SecretPemKeySet(new Dictionary<string, string>(envelope.Keys, StringComparer.Ordinal), envelope, version);
    }

    /// <summary>Serialises a set in the wire format (used by tests and operator tooling).</summary>
    /// <param name="pemKeys">PEM text by id.</param>
    /// <param name="activeId">The active id.</param>
    /// <param name="generation">The generation, or null to leave it out.</param>
    /// <param name="retired">Retired ids, or null.</param>
    /// <param name="createdAt">Creation times by id, or null.</param>
    /// <returns>The JSON text.</returns>
    public static string ToJson(IReadOnlyDictionary<string, string?> pemKeys, string activeId, int? generation = null, IEnumerable<string>? retired = null, IReadOnlyDictionary<string, DateTimeOffset>? createdAt = null) =>
        KeySetEnvelope.ToJson(activeId, pemKeys, generation, null, retired, createdAt);
}
