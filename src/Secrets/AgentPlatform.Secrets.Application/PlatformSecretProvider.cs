// File: PlatformSecretProvider.cs
// The real IPlatformSecretProvider: a cache in front of one ISecretStore.
//   * Read at host start by the warm-up (fails fast), cached in memory, re-read when older than Secrets:RefreshInterval and on demand.
//   * A failed refresh keeps serving the last good value (a warning, with no value, key id, name or path) until Secrets:MaxStaleness, after
//     which calls fail with SecretStaleException. After a failure the next attempt waits a short backoff, so a degraded vault is not hammered
//     (this is the circuit breaker; the per-request timeout is in the adapter).
//   * A refresh that observes a different version raises Rotated, so key-ring consumers re-resolve without a restart.
// Time comes from an injected TimeProvider so rotation and staleness are testable without waiting.
// Nothing here logs a secret value, a key id, a vault path or a logical name; only counts and exception type names.

using System.Collections.Concurrent;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Secrets.Application;

/// <summary>Caching, refreshing, rotation-aware secret provider.</summary>
public sealed class PlatformSecretProvider : IPlatformSecretProvider
{
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(10);

    private sealed record Entry(SecretValue Value, DateTimeOffset LoadedAt, DateTimeOffset? BackoffUntil);

    private readonly ISecretStore _store;
    private readonly SecretsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PlatformSecretProvider> _logger;
    private readonly ConcurrentDictionary<SecretName, Entry> _cache = new();
    private readonly ConcurrentDictionary<SecretName, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<SecretName, SecretKeyRing> _rings = new();

    /// <summary>Creates the provider.</summary>
    /// <param name="store">The vault adapter.</param>
    /// <param name="options">The validated settings.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger (never given a value).</param>
    public PlatformSecretProvider(ISecretStore store, SecretsOptions options, TimeProvider time, ILogger<PlatformSecretProvider> logger)
    {
        options.Validate();
        _store = store;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    public event Action<SecretRotatedEventArgs>? Rotated;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A cached value younger than the refresh interval is returned.
    /// 2. Otherwise refresh through the store (single flight per name).
    /// </remarks>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(name, out var entry) && _time.GetUtcNow() - entry.LoadedAt < _options.RefreshInterval)
        {
            return Task.FromResult(entry.Value);
        }

        return RefreshOneAsync(name, force: false, ct);
    }

    /// <inheritdoc/>
    /// <remarks>Specific versions are immutable, so they are read straight through the store (not cached).</remarks>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct = default) =>
        _store.GetVersionAsync(name, version, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the current value (cache aware).
    /// 2. Re-use the parsed ring when the version is unchanged; otherwise parse and validate it.
    /// </remarks>
    public async Task<SecretKeyRing> GetKeyRingAsync(SecretName name, CancellationToken ct = default)
    {
        var value = await GetAsync(name, ct).ConfigureAwait(false);
        if (_rings.TryGetValue(name, out var ring) && ring.Version == value.Version)
        {
            return ring;
        }

        var parsed = SecretKeyRing.Parse(value.Reveal(), value.Version);
        _rings[name] = parsed;
        return parsed;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For every cached name force a read; a failure is counted and logged, never thrown (the last good value stays).
    /// 2. Log the count of failures only.
    /// </remarks>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var failed = 0;
        foreach (var name in _cache.Keys.ToArray())
        {
            try
            {
                await RefreshOneAsync(name, force: true, ct).ConfigureAwait(false);
            }
            catch (SecretException)
            {
                failed++;
            }
        }

        if (failed > 0)
        {
            _logger.LogWarning("Secret refresh finished with {FailedCount} failure(s); last good values stay in use until the maximum staleness.", failed);
        }
    }

    /// <inheritdoc/>
    public async Task WarmUpAsync(IEnumerable<SecretName> names, CancellationToken ct = default)
    {
        foreach (var name in names)
        {
            await RefreshOneAsync(name, force: true, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Reads one secret through the store, updating the cache, raising Rotated and applying the stale-while-failing rule.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="force">True to ignore the refresh interval and the failure backoff.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The fresh value, or the last good one while failing within the maximum staleness.</returns>
    /// <exception cref="SecretStaleException">The refresh failed and the cached value is older than the maximum staleness.</exception>
    /// <exception cref="SecretException">The refresh failed and nothing is cached.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Take the per-name lock; re-check the cache (another caller may have refreshed).
    /// 2. Read from the store; on success store it and, when the version changed from a cached one, raise Rotated.
    /// 3. On failure with a cached value: inside the maximum staleness serve it (and back off); past it throw SecretStaleException.
    /// 4. On failure with nothing cached: rethrow.
    /// </remarks>
    private async Task<SecretValue> RefreshOneAsync(SecretName name, bool force, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            _cache.TryGetValue(name, out var existing);
            if (!force && existing is not null)
            {
                if (now - existing.LoadedAt < _options.RefreshInterval)
                {
                    return existing.Value;
                }

                if (existing.BackoffUntil is { } until && now < until)
                {
                    return ServeStaleOrThrow(existing, now, null);
                }
            }

            SecretValue fresh;
            try
            {
                fresh = await _store.GetAsync(name, ct).ConfigureAwait(false);
            }
            catch (SecretException ex) when (existing is not null)
            {
                _cache[name] = existing with { BackoffUntil = now + FailureBackoff };
                return ServeStaleOrThrow(existing, now, ex);
            }

            _cache[name] = new Entry(fresh, now, null);
            if (existing is not null && existing.Value.Version != fresh.Version)
            {
                RaiseRotated(name, fresh.Version);
            }

            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Returns the cached value while it is within the maximum staleness, otherwise throws.</summary>
    /// <param name="existing">The cached entry.</param>
    /// <param name="now">The current time.</param>
    /// <param name="failure">The refresh failure, if any.</param>
    /// <returns>The last good value.</returns>
    private SecretValue ServeStaleOrThrow(Entry existing, DateTimeOffset now, SecretException? failure)
    {
        if (now - existing.LoadedAt > _options.MaxStaleness)
        {
            throw new SecretStaleException(failure);
        }

        _logger.LogWarning("A secret refresh failed ({Failure}); serving the last good value.", failure?.GetType().Name ?? "backoff");
        return existing.Value;
    }

    /// <summary>Raises <see cref="Rotated"/>, isolating handler failures.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="version">The new version.</param>
    private void RaiseRotated(SecretName name, string version)
    {
        var handlers = Rotated;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action<SecretRotatedEventArgs>>())
        {
            try
            {
                handler(new SecretRotatedEventArgs(name, version));
            }
            catch (Exception ex)
            {
                _logger.LogWarning("A secret rotation handler failed ({Failure}).", ex.GetType().Name);
            }
        }
    }
}
