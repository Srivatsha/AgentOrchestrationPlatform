// File: PlatformSecretProvider.cs
// The real IPlatformSecretProvider: a cache in front of one ISecretStore.
//   * Read at host start by the warm-up (fails fast), cached in memory, re-read when older than Secrets:RefreshInterval and on demand.
//   * A failed refresh keeps serving the last good value (a warning, with no value, key id, name or path) until Secrets:MaxStaleness, after
//     which calls fail with SecretStaleException. After a failure the next attempt waits a short backoff, so a degraded vault is not hammered
//     (this is the circuit breaker; the per-request timeout is in the adapter).
//   * A refresh that observes a different version raises Rotated, so key-ring consumers re-resolve without a restart.
//   * A refreshed key set (ring or PEM set) must pass KeySetChangePolicy (VS-08): one that drops a key still needed, or activates a key without a
//     higher generation, is REFUSED: the last accepted set keeps being served, a warning with no id/name/path is logged and ISecretHealth flags it.
// Time comes from an injected TimeProvider so rotation and staleness are testable without waiting.
// Nothing here logs a secret value, a key id, a vault path or a logical name; only counts and exception type names.

using System.Collections.Concurrent;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Secrets.Application;

/// <summary>Caching, refreshing, rotation-aware secret provider.</summary>
public sealed class PlatformSecretProvider : IPlatformSecretProvider, ISecretHealth
{
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(10);

    private sealed record Entry(SecretValue Value, DateTimeOffset LoadedAt, DateTimeOffset? BackoffUntil);

    private readonly ISecretStore _store;
    private readonly SecretsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PlatformSecretProvider> _logger;
    private readonly ISecretAuditSink? _audit;
    private readonly ConcurrentDictionary<SecretName, Entry> _cache = new();
    private readonly ConcurrentDictionary<SecretName, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<SecretName, IVersionedKeySet> _accepted = new();
    private readonly ConcurrentDictionary<SecretName, (string Version, KeySetRefusal Reason)> _refused = new();
    private readonly ConcurrentDictionary<SecretName, KeySetKind> _kinds = new();
    private readonly ConcurrentDictionary<SecretName, Func<IVersionedKeySet, bool>> _validators = new();
    private readonly object _acceptLock = new();

    /// <summary>Creates the provider.</summary>
    /// <param name="store">The vault adapter.</param>
    /// <param name="options">The validated settings.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger (never given a value).</param>
    /// <param name="audit">The optional audit sink: first reads, version changes and key-set refresh outcomes by secret NAME only (never a cached read).</param>
    public PlatformSecretProvider(ISecretStore store, SecretsOptions options, TimeProvider time, ILogger<PlatformSecretProvider> logger, ISecretAuditSink? audit = null)
    {
        _audit = audit;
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
    /// 1. SE-L04: a customer credential name (credentials/...) is never served by the PLATFORM provider: it is answered "not found" before any store is asked. Only the Credential Broker reads those names, through its own store.
    /// 2. A cached value younger than the refresh interval is returned.
    /// 3. Otherwise refresh through the store (single flight per name).
    /// </remarks>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct = default)
    {
        RefuseCustomerCredential(name);
        if (_cache.TryGetValue(name, out var entry) && _time.GetUtcNow() - entry.LoadedAt < _options.RefreshInterval)
        {
            return Task.FromResult(entry.Value);
        }

        return RefreshOneAsync(name, force: false, ct);
    }

    /// <inheritdoc/>
    /// <remarks>Specific versions are immutable, so they are read straight through the store (not cached).</remarks>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct = default)
    {
        RefuseCustomerCredential(name);
        return _store.GetVersionAsync(name, version, ct);
    }

    /// <summary>Refuses a customer credential name (SE-L04): the platform's own secrets are keys and passwords, never a tenant's logins, so a host that asks for one gets "not found".</summary>
    /// <param name="name">The requested logical name.</param>
    /// <exception cref="SecretNotFoundException">The name is under the credentials/ prefix.</exception>
    private static void RefuseCustomerCredential(SecretName name)
    {
        if (name.Value.StartsWith(CredentialSecretNaming.Prefix + "/", StringComparison.Ordinal))
        {
            throw new SecretNotFoundException();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the current value (cache aware).
    /// 2. Accept it as the ring (see <see cref="Accept"/>): the first ring is taken as it is; a later one must pass the change policy, otherwise the last
    ///    accepted ring is returned and the secret is flagged RefusedRefresh.
    /// </remarks>
    public async Task<SecretKeyRing> GetKeyRingAsync(SecretName name, CancellationToken ct = default)
    {
        var value = await GetAsync(name, ct).ConfigureAwait(false);
        return (SecretKeyRing)Accept(name, KeySetKind.Ring, value);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: as <see cref="GetKeyRingAsync"/>, with the legacy plain base64 key accepted as the one-key ring "legacy".</remarks>
    public async Task<SecretKeyRing> GetSigningKeyRingAsync(SecretName name, CancellationToken ct = default)
    {
        var value = await GetAsync(name, ct).ConfigureAwait(false);
        return (SecretKeyRing)Accept(name, KeySetKind.SigningRing, value);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: as <see cref="GetKeyRingAsync"/>, for a PEM key set (a plain PEM is the one-key set "legacy").</remarks>
    public async Task<SecretPemKeySet> GetPemKeySetAsync(SecretName name, CancellationToken ct = default)
    {
        var value = await GetAsync(name, ct).ConfigureAwait(false);
        return (SecretPemKeySet)Accept(name, KeySetKind.Pem, value);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. List every secret this provider has read or accepted as a key set.
    /// 2. A key set whose latest version was refused is RefusedRefresh with the refusal as the reason.
    /// 3. Otherwise a key set with a single key is RotationNeeded (SingleKeyOnly), and one with a key older than Secrets:Rotation:MaxAgeDays by its
    ///    createdAt is RotationNeeded (KeyTooOld); a key without createdAt is of unknown age and is not flagged.
    /// 4. Everything else is Ok.
    /// </remarks>
    public IReadOnlyList<SecretHealthItem> GetHealth()
    {
        var now = _time.GetUtcNow();
        var maxAge = TimeSpan.FromDays(_options.Rotation.MaxAgeDays);
        var names = _cache.Keys.Concat(_kinds.Keys).Distinct().OrderBy(n => n.Value, StringComparer.Ordinal);
        var items = new List<SecretHealthItem>();
        foreach (var name in names)
        {
            if (_refused.TryGetValue(name, out var refusal) && _accepted.ContainsKey(name))
            {
                items.Add(new SecretHealthItem(name.Value, SecretHealthState.RefusedRefresh, SecretHealthReasons.For(refusal.Reason)));
            }
            else if (_accepted.TryGetValue(name, out var set) && set.KeyIds.Count < 2)
            {
                items.Add(new SecretHealthItem(name.Value, SecretHealthState.RotationNeeded, SecretHealthReasons.SingleKeyOnly));
            }
            else if (set is not null && set.CreatedAt.Values.Any(created => now - created > maxAge))
            {
                items.Add(new SecretHealthItem(name.Value, SecretHealthState.RotationNeeded, SecretHealthReasons.KeyTooOld));
            }
            else
            {
                items.Add(new SecretHealthItem(name.Value, SecretHealthState.Ok, SecretHealthReasons.None));
            }
        }

        return items;
    }

    private enum KeySetKind
    {
        Ring,
        SigningRing,
        Pem,
    }

    /// <summary>Turns a read value into the accepted key set of its kind, applying the change policy to a new version.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="kind">Which key set type the name holds.</param>
    /// <param name="value">The value just read.</param>
    /// <returns>The accepted set: the new one when it passes, otherwise the last accepted one.</returns>
    /// <exception cref="SecretConfigurationException">There is no accepted set yet and the value is not a valid one.</exception>
    /// <remarks>
    /// Steps:
    /// 1. The accepted set of this version, or a version already refused, is returned without parsing again.
    /// 2. Parse; an invalid new text is refused (InvalidRing) when a set was accepted before, otherwise it throws (a host cannot start on it). The same
    ///    holds when the consumer's registered validator says it cannot load the set (a PEM it cannot import, a private key in a public set).
    /// 3. Evaluate the change policy; a refusal keeps the previous set, records the reason and logs a warning with no id, name or path.
    /// 4. An accepted set replaces the previous one and clears any refusal flag; a read of the already accepted version also clears it.
    /// </remarks>
    private IVersionedKeySet Accept(SecretName name, KeySetKind kind, SecretValue value)
    {
        lock (_acceptLock)
        {
            _kinds[name] = kind;
            _accepted.TryGetValue(name, out var current);
            if (current is not null && current.Version == value.Version)
            {
                // The vault is back on the accepted version (a bad newer version was removed or rolled back): nothing is refused any more.
                _refused.TryRemove(name, out _);
                return current;
            }

            if (current is not null && _refused.TryGetValue(name, out var seen) && seen.Version == value.Version)
            {
                return current;
            }

            IVersionedKeySet parsed;
            try
            {
                parsed = kind switch
                {
                    KeySetKind.Pem => SecretPemKeySet.Parse(value.Reveal(), value.Version),
                    KeySetKind.SigningRing => SecretKeyRing.Parse(value.Reveal(), value.Version, allowLegacySingleKey: true),
                    _ => SecretKeyRing.Parse(value.Reveal(), value.Version),
                };
            }
            catch (SecretConfigurationException) when (current is not null)
            {
                return Refuse(name, value.Version, KeySetRefusal.InvalidRing, current);
            }

            if (!ConsumerAccepts(name, parsed))
            {
                if (current is not null)
                {
                    return Refuse(name, value.Version, KeySetRefusal.InvalidRing, current);
                }

                throw new SecretConfigurationException("A stored key set is not usable by the host that reads it.");
            }

            var verdict = KeySetChangePolicy.Evaluate(current, parsed);
            if (verdict != KeySetRefusal.None)
            {
                return Refuse(name, value.Version, verdict, current!);
            }

            _accepted[name] = parsed;
            _refused.TryRemove(name, out _);
            Report(SecretAuditKind.RefreshAccepted, name, null);
            return parsed;
        }
    }

    /// <inheritdoc/>
    public void RegisterKeySetValidator(SecretName name, Func<IVersionedKeySet, bool> validator) => _validators[name] = validator;

    /// <summary>Asks the consumer's registered check whether it can use a parsed set; no check means yes, an exception means no.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="set">The parsed set.</param>
    /// <returns>True when usable.</returns>
    private bool ConsumerAccepts(SecretName name, IVersionedKeySet set)
    {
        if (!_validators.TryGetValue(name, out var validator))
        {
            return true;
        }

        try
        {
            return validator(set);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private IVersionedKeySet Refuse(SecretName name, string version, KeySetRefusal reason, IVersionedKeySet current)
    {
        _refused[name] = (version, reason);
        Report(SecretAuditKind.RefreshRefused, name, reason.ToString());
        _logger.LogWarning("A refreshed key set was refused ({Reason}); the last good set stays in use.", reason);
        return current;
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
    /// 0. SE-R3-08: refuse a customer credential name (credentials/...) here too, so WarmUp and Refresh can never read one through the platform store.
    /// 1. Take the per-name lock; re-check the cache (another caller may have refreshed).
    /// 2. Read from the store; on success store it and, when the version changed from a cached one, raise Rotated.
    /// 3. On failure with a cached value: inside the maximum staleness serve it (and back off); past it throw SecretStaleException.
    /// 4. On failure with nothing cached: rethrow.
    /// </remarks>
    private async Task<SecretValue> RefreshOneAsync(SecretName name, bool force, CancellationToken ct)
    {
        RefuseCustomerCredential(name);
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
            if (existing is null)
            {
                Report(SecretAuditKind.FirstRead, name, null);
            }
            else if (existing.Value.Version != fresh.Version)
            {
                Report(SecretAuditKind.VersionChanged, name, null);
            }

            if (_kinds.TryGetValue(name, out var kind))
            {
                // Evaluate a key set at refresh time so a refusal is flagged even if no consumer re-reads it; an invalid first value is the caller's concern.
                try
                {
                    Accept(name, kind, fresh);
                }
                catch (SecretConfigurationException)
                {
                    // No accepted set exists to keep; the consumer's own read reports it.
                }
            }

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

    /// <summary>Reports one event to the optional audit sink (name and fixed reason only); a sink failure never reaches the caller.</summary>
    /// <param name="kind">What happened.</param>
    /// <param name="name">The logical name.</param>
    /// <param name="reason">The fixed refusal reason, or null.</param>
    private void Report(SecretAuditKind kind, SecretName name, string? reason)
    {
        if (_audit is null)
        {
            return;
        }

        try
        {
            _audit.Record(new SecretAuditEvent(kind, name.Value, reason));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("The secret audit sink failed ({Failure}).", ex.GetType().Name);
        }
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
