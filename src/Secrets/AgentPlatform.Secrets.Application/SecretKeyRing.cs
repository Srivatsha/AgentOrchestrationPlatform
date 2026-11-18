// File: SecretKeyRing.cs
// The key ring wire format stored in a vault, the same for every adapter: JSON {"active":"<id>","keys":{"<id>":"<base64 of 32 bytes>"}}.
// Adapters never parse it; this class does, and validates it (32-byte non-zero keys, id of 1 to 100 safe characters, the active id present).
// ToString() and the exposed members never show key material or key ids (ids only through KeyIds for the consumer that must pick a key).

using System.Text.Json;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>An immutable, validated ring of 256-bit keys with one active id (new writes use it; the others stay for decryption).</summary>
public sealed class SecretKeyRing
{
    private readonly Dictionary<string, byte[]> _keys;

    private SecretKeyRing(Dictionary<string, byte[]> keys, string activeId, string version)
    {
        _keys = keys;
        ActiveId = activeId;
        Version = version;
    }

    /// <summary>Gets the id of the key new writes use.</summary>
    public string ActiveId { get; }

    /// <summary>Gets the vault version label of the secret this ring was parsed from.</summary>
    public string Version { get; }

    /// <summary>Gets every key id in the ring.</summary>
    public IReadOnlyCollection<string> KeyIds => _keys.Keys;

    /// <summary>Gets a copy of one key.</summary>
    /// <param name="id">The key id.</param>
    /// <returns>A copy of the 32 key bytes, or null when the ring does not hold it.</returns>
    public byte[]? GetKey(string id) => _keys.TryGetValue(id, out var key) ? (byte[])key.Clone() : null;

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
    /// <returns>The ring.</returns>
    /// <exception cref="SecretConfigurationException">The text is not a valid ring (the message never echoes any of it).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Parse the JSON; require an object with a string "active" and an object "keys".
    /// 2. For every key: id 1 to 100 letters, digits, '.', '_' or '-'; base64 of exactly 32 bytes, not all zero.
    /// 3. Require the active id to be among the keys.
    /// </remarks>
    public static SecretKeyRing Parse(string json, string version)
    {
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string? active;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("active", out var activeEl) || activeEl.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("keys", out var keysEl) || keysEl.ValueKind != JsonValueKind.Object)
            {
                throw Invalid();
            }

            active = activeEl.GetString();
            foreach (var entry in keysEl.EnumerateObject())
            {
                var id = entry.Name;
                if (id.Length is < 1 or > 100 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                {
                    throw Invalid();
                }

                if (entry.Value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid();
                }

                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(entry.Value.GetString() ?? string.Empty);
                }
                catch (FormatException)
                {
                    throw Invalid();
                }

                if (bytes.Length != 32 || bytes.All(b => b == 0))
                {
                    throw Invalid();
                }

                keys[id] = bytes;
            }
        }
        catch (JsonException)
        {
            throw Invalid();
        }

        if (string.IsNullOrEmpty(active) || !keys.ContainsKey(active))
        {
            throw Invalid();
        }

        return new SecretKeyRing(keys, active, version);
    }

    /// <summary>Serialises a ring in the wire format (used by tests and operator tooling).</summary>
    /// <param name="base64Keys">Key id to base64 text.</param>
    /// <param name="activeId">The active id.</param>
    /// <returns>The JSON text.</returns>
    public static string ToJson(IReadOnlyDictionary<string, string?> base64Keys, string activeId) =>
        JsonSerializer.Serialize(new { active = activeId, keys = base64Keys });

    private static SecretConfigurationException Invalid() =>
        new("A stored key ring is not valid: expected {\"active\":id,\"keys\":{id:base64 of 32 non-zero bytes}} with the active id present.");
}
