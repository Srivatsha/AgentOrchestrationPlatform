// File: AuditSessionCache.cs
// The bounded memory of token ids (jti) that already wrote access.session.first-seen (build-platform-audit, threat note section 5). One instance per host
// (a singleton registered by AddRequestAudit), so the row is written once per token id per host process. Bounded: when the capacity is reached the whole
// set is cleared (simple and safe: the worst case is a second first-seen row for a token that is still in use, never an unbounded set). The capacity is a
// constructor argument so a test can prove the clearing with a small number (QA-11).

using System.Collections.Concurrent;

namespace AgentPlatform.Audit.AspNetCore;

/// <summary>Remembers which token ids already wrote their first-seen row.</summary>
public sealed class AuditSessionCache
{
    /// <summary>The production capacity.</summary>
    public const int DefaultCapacity = 100_000;

    private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.Ordinal);
    private readonly int _capacity;

    /// <summary>Creates the cache.</summary>
    /// <param name="capacity">The most token ids remembered before the set is cleared (at least 1).</param>
    public AuditSessionCache(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>Gets how many token ids are remembered now.</summary>
    public int Count => _seen.Count;

    /// <summary>Marks a token id as seen and tells whether this was the first time.</summary>
    /// <param name="tokenId">The token id (jti).</param>
    /// <returns>True the first time the id is seen (since the last clearing); false afterwards.</returns>
    /// <remarks>Steps: when the set is full, clear it first; then try to add the id; a successful add is the first sighting.</remarks>
    public bool TryMarkFirst(string tokenId)
    {
        if (_seen.Count >= _capacity)
        {
            _seen.Clear();
        }

        return _seen.TryAdd(tokenId, 0);
    }
}
