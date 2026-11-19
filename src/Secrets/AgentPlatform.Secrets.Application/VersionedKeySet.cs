// File: VersionedKeySet.cs
// What every key set stored in a vault has in common (the 32-byte symmetric ring and the PEM key set): an active id, the ids it holds, and the rotation
// metadata added by VS-08 / VS-15: generation, rotatedAt, per-key createdAt and the retired ids. Also the shared envelope parser and the change policy
// that decides whether a refreshed set may replace the last accepted one.
//
// Wire format (JSON). Every field after "keys" is optional; a missing field means "unknown / zero":
//   {"active":"<id>","generation":3,"rotatedAt":"2026-11-18T10:00:00Z","retired":["<id>"],"createdAt":{"<id>":"2026-11-18T10:00:00Z"},"keys":{"<id>":"<material>"}}
// Never logs or exposes key material or key ids; refusal reasons are a fixed enum.

using System.Globalization;
using System.Text.Json;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>Why a refreshed key set was not accepted. Fixed values: they are what the secret-health API reports.</summary>
public enum KeySetRefusal
{
    /// <summary>Accepted.</summary>
    None = 0,

    /// <summary>The new text is not a valid key set.</summary>
    InvalidRing,

    /// <summary>The generation went down.</summary>
    GenerationRegressed,

    /// <summary>The active id changed without a higher generation.</summary>
    UnannouncedActivation,

    /// <summary>A key id the previous set held was dropped without being announced, or while it was still the active key.</summary>
    DroppedKeyInUse,

    /// <summary>A key id kept its name but its material changed.</summary>
    KeyMaterialChanged,

    /// <summary>The active id changed to an id the previous set did not already list (a new key may not be added and activated in one step).</summary>
    UnlistedActivation,

    /// <summary>The active id is also in the retired list.</summary>
    ActiveKeyRetired,

    /// <summary>An id that was retired (and no longer held) came back into the set.</summary>
    RetiredKeyReturned,

    /// <summary>The generation jumped by more than the allowed step, or sits at the top of the integer range.</summary>
    GenerationOutOfRange,
}

/// <summary>The common, read-only view of a stored key set.</summary>
public interface IVersionedKeySet
{
    /// <summary>Gets the id new writes and signatures use.</summary>
    string ActiveId { get; }

    /// <summary>Gets every id the set holds.</summary>
    IReadOnlyCollection<string> KeyIds { get; }

    /// <summary>Gets the rotation generation (0 when the stored text carries none).</summary>
    int Generation { get; }

    /// <summary>Gets the time of the last rotation step, when recorded.</summary>
    DateTimeOffset? RotatedAt { get; }

    /// <summary>Gets the ids announced as retired.</summary>
    IReadOnlyCollection<string> Retired { get; }

    /// <summary>Gets when each key was created, for the keys that record it.</summary>
    IReadOnlyDictionary<string, DateTimeOffset> CreatedAt { get; }

    /// <summary>Gets the vault version label of the source.</summary>
    string Version { get; }

    /// <summary>Tells whether this set holds the same material under an id as another set does.</summary>
    /// <param name="other">The other set.</param>
    /// <param name="id">The id.</param>
    /// <returns>True when both hold the id with identical material.</returns>
    bool HasSameMaterial(IVersionedKeySet other, string id);
}

/// <summary>The parsed JSON envelope shared by every key set type.</summary>
/// <param name="ActiveId">The active id.</param>
/// <param name="Generation">The generation.</param>
/// <param name="RotatedAt">The rotation time.</param>
/// <param name="Retired">The retired ids.</param>
/// <param name="CreatedAt">Creation times by id.</param>
/// <param name="Keys">The raw key material text by id.</param>
internal sealed record KeySetEnvelope(
    string ActiveId,
    int Generation,
    DateTimeOffset? RotatedAt,
    IReadOnlyList<string> Retired,
    IReadOnlyDictionary<string, DateTimeOffset> CreatedAt,
    IReadOnlyDictionary<string, string> Keys)
{
    /// <summary>The id given to a pre-ring single value (a plain base64 key or a plain PEM).</summary>
    public const string LegacyId = "legacy";

    /// <summary>Tells whether an id is 1 to 100 letters, digits, '.', '_' or '-'.</summary>
    /// <param name="id">The id.</param>
    /// <returns>True when valid.</returns>
    public static bool IsValidId(string id) =>
        id.Length is >= 1 and <= 100 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>Wraps a pre-ring single value as a one-key set with id "legacy" and generation 0.</summary>
    /// <param name="material">The plain value.</param>
    /// <returns>The envelope.</returns>
    public static KeySetEnvelope Legacy(string material) => new(
        LegacyId, 0, null, Array.Empty<string>(), new Dictionary<string, DateTimeOffset>(), new Dictionary<string, string> { [LegacyId] = material.Trim() });

    /// <summary>Parses the envelope; the key material strings are validated by the caller.</summary>
    /// <param name="json">The stored text.</param>
    /// <returns>The envelope, or null when the text is malformed (the caller throws its own non-echoing exception).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the JSON; require an object with a string "active" and an object "keys" of string values with valid ids.
    /// 2. Read the optional generation (non-negative integer), rotatedAt (ISO 8601), retired (array of valid ids) and createdAt (object of ISO 8601 by id).
    /// 3. Require the active id to be among the keys. Any wrong type returns null.
    /// </remarks>
    public static KeySetEnvelope? TryParse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("active", out var activeEl) || activeEl.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("keys", out var keysEl) || keysEl.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in keysEl.EnumerateObject())
            {
                if (!IsValidId(entry.Name) || entry.Value.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                keys[entry.Name] = entry.Value.GetString() ?? string.Empty;
            }

            var generation = 0;
            if (root.TryGetProperty("generation", out var genEl)
                && (genEl.ValueKind != JsonValueKind.Number || !genEl.TryGetInt32(out generation) || generation < 0))
            {
                return null;
            }

            DateTimeOffset? rotatedAt = null;
            if (root.TryGetProperty("rotatedAt", out var rotEl))
            {
                if (rotEl.ValueKind != JsonValueKind.String || !TryDate(rotEl.GetString(), out var parsed))
                {
                    return null;
                }

                rotatedAt = parsed;
            }

            var retired = new List<string>();
            if (root.TryGetProperty("retired", out var retEl))
            {
                if (retEl.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                foreach (var item in retEl.EnumerateArray())
                {
                    var id = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                    if (id is null || !IsValidId(id))
                    {
                        return null;
                    }

                    retired.Add(id);
                }
            }

            var created = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            if (root.TryGetProperty("createdAt", out var crEl))
            {
                if (crEl.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                foreach (var entry in crEl.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.String || !TryDate(entry.Value.GetString(), out var when))
                    {
                        return null;
                    }

                    if (keys.ContainsKey(entry.Name))
                    {
                        created[entry.Name] = when;
                    }
                }
            }

            var active = activeEl.GetString();
            return string.IsNullOrEmpty(active) || !keys.ContainsKey(active) ? null : new KeySetEnvelope(active, generation, rotatedAt, retired, created, keys);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Serialises an envelope in the wire format.</summary>
    /// <param name="activeId">The active id.</param>
    /// <param name="keys">Material by id.</param>
    /// <param name="generation">The generation, or null to leave it out.</param>
    /// <param name="rotatedAt">The rotation time, or null to leave it out.</param>
    /// <param name="retired">Retired ids, or null to leave them out.</param>
    /// <param name="createdAt">Creation times, or null to leave them out.</param>
    /// <returns>The JSON text.</returns>
    public static string ToJson(string activeId, IReadOnlyDictionary<string, string?> keys, int? generation, DateTimeOffset? rotatedAt, IEnumerable<string>? retired, IReadOnlyDictionary<string, DateTimeOffset>? createdAt)
    {
        var map = new Dictionary<string, object?> { ["active"] = activeId };
        if (generation is not null)
        {
            map["generation"] = generation.Value;
        }

        if (rotatedAt is not null)
        {
            map["rotatedAt"] = rotatedAt.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        }

        if (retired is not null)
        {
            map["retired"] = retired.ToArray();
        }

        if (createdAt is not null)
        {
            map["createdAt"] = createdAt.ToDictionary(p => p.Key, p => p.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }

        map["keys"] = keys;
        return JsonSerializer.Serialize(map);
    }

    private static bool TryDate(string? text, out DateTimeOffset value) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
}

/// <summary>Decides whether a refreshed key set may replace the last accepted one (VS-08).</summary>
public static class KeySetChangePolicy
{
    /// <summary>The largest generation increase one refresh may bring (a rotation step is +1; the bound leaves room for skipped steps only).</summary>
    public const int MaxGenerationStep = 1000;

    /// <summary>Evaluates a candidate against the last accepted set.</summary>
    /// <param name="previous">The last accepted set, or null for the first one (always accepted).</param>
    /// <param name="next">The candidate.</param>
    /// <returns><see cref="KeySetRefusal.None"/> to accept, otherwise the reason it is refused.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No previous set: accept.
    /// 2. A lower generation is refused. A jump of more than <see cref="MaxGenerationStep"/>, or a generation within that distance of int.MaxValue,
    ///    is refused (GenerationOutOfRange; the last good set stays, so a later normal rotation still works). An id that kept its name with
    ///    different material is refused.
    /// 3. A changed active id needs a strictly higher generation (the rotation step 2: switch to the other key), and the new active id must already
    ///    be listed in the previous set (UnlistedActivation: add the key first, switch to it in a later step).
    /// 4. The active id may not be in the retired list (new or previous), and an id retired earlier and no longer held may not come back.
    /// 5. A dropped id needs all of: a strictly higher generation, a place in the retired list (the new list, or the previous one), and not being
    ///    the key that was active in the previous set (the old key stays for the whole change window; rotation steps 1 and 3 drop only a key that is
    ///    not active).
    /// </remarks>
    public static KeySetRefusal Evaluate(IVersionedKeySet? previous, IVersionedKeySet next)
    {
        if (previous is null)
        {
            return KeySetRefusal.None;
        }

        if (next.Generation < previous.Generation)
        {
            return KeySetRefusal.GenerationRegressed;
        }

        if ((long)next.Generation - previous.Generation > MaxGenerationStep || next.Generation >= int.MaxValue - MaxGenerationStep)
        {
            return KeySetRefusal.GenerationOutOfRange;
        }

        foreach (var id in previous.KeyIds.Where(i => next.KeyIds.Contains(i)))
        {
            if (!previous.HasSameMaterial(next, id))
            {
                return KeySetRefusal.KeyMaterialChanged;
            }
        }

        var raised = next.Generation > previous.Generation;
        if (!string.Equals(next.ActiveId, previous.ActiveId, StringComparison.Ordinal) && !raised)
        {
            return KeySetRefusal.UnannouncedActivation;
        }

        if (!string.Equals(next.ActiveId, previous.ActiveId, StringComparison.Ordinal) && !previous.KeyIds.Contains(next.ActiveId))
        {
            return KeySetRefusal.UnlistedActivation;
        }

        if (next.Retired.Contains(next.ActiveId) || previous.Retired.Contains(next.ActiveId))
        {
            return KeySetRefusal.ActiveKeyRetired;
        }

        if (previous.Retired.Any(r => !previous.KeyIds.Contains(r) && next.KeyIds.Contains(r)))
        {
            return KeySetRefusal.RetiredKeyReturned;
        }

        foreach (var dropped in previous.KeyIds.Where(i => !next.KeyIds.Contains(i)))
        {
            var announced = next.Retired.Contains(dropped) || previous.Retired.Contains(dropped);
            if (!raised || !announced || string.Equals(dropped, previous.ActiveId, StringComparison.Ordinal))
            {
                return KeySetRefusal.DroppedKeyInUse;
            }
        }

        return KeySetRefusal.None;
    }
}
