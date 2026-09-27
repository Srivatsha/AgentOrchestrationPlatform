// File: SemaphoreSessionCapacityGovernor.cs
// The real semaphore component-technical-specification.md §6 requires ("a semaphore, not an
// assumption of infinite scale"). One SemaphoreSlim per target type, created lazily and sized
// from SessionCapacityOptions the first time that target type is seen. This is the ONLY class
// in the component that owns concurrency-limiting state - ISessionProvider implementations
// never track their own counters.

namespace AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using System.Collections.Concurrent;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Domain.Exceptions;

/// <summary>
/// Real, semaphore-backed implementation of <see cref="ISessionCapacityGovernor"/>, one
/// <see cref="SemaphoreSlim"/> per target type.
/// </summary>
public sealed class SemaphoreSessionCapacityGovernor : ISessionCapacityGovernor
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _semaphoresByTargetType = new();
    private readonly SessionCapacityOptions _options;

    /// <summary>Creates the governor from its configured per-target-type ceilings.</summary>
    /// <param name="options">The configured concurrency ceilings, per target type and default.</param>
    public SemaphoreSessionCapacityGovernor(SessionCapacityOptions options)
    {
        _options = options;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Resolve (or lazily create) the SemaphoreSlim for this target type, sized from the
    ///    configured per-target-type ceiling or the configured default.
    /// 2. Attempt an immediate, non-blocking acquire (WaitAsync(0)/Wait(0) semantics via
    ///    SemaphoreSlim.Wait(TimeSpan.Zero)) - OpenAsync must never block waiting for capacity,
    ///    it must fail fast so the caller can queue and retry at its own layer.
    /// 3. On success, return a disposable release token; on failure, throw
    ///    SessionCapacityExceededException naming the exhausted target type and its ceiling.
    /// </remarks>
    public IDisposable Acquire(string targetType)
    {
        var semaphore = _semaphoresByTargetType.GetOrAdd(targetType, CreateSemaphoreFor);

        if (!semaphore.Wait(TimeSpan.Zero))
        {
            var max = ResolveMaxConcurrentSessions(targetType);
            throw new SessionCapacityExceededException(targetType, max);
        }

        return new ReleaseToken(semaphore);
    }

    /// <summary>Creates a correctly-sized semaphore for a target type seen for the first time.</summary>
    /// <param name="targetType">The target type to size a semaphore for.</param>
    /// <returns>A new <see cref="SemaphoreSlim"/> whose initial and maximum count both equal the configured ceiling.</returns>
    private SemaphoreSlim CreateSemaphoreFor(string targetType)
    {
        var max = ResolveMaxConcurrentSessions(targetType);
        return new SemaphoreSlim(max, max);
    }

    /// <summary>Resolves the configured concurrency ceiling for a target type, falling back to the configured default.</summary>
    /// <param name="targetType">The target type to resolve a ceiling for.</param>
    /// <returns>The per-target-type ceiling if configured, otherwise the default.</returns>
    private int ResolveMaxConcurrentSessions(string targetType) =>
        _options.MaxConcurrentSessionsByTargetType.TryGetValue(targetType, out var configured) ? configured : _options.DefaultMaxConcurrentSessions;

    /// <summary>Releases exactly one semaphore permit when disposed - the object <see cref="Acquire"/> hands back to its caller.</summary>
    private sealed class ReleaseToken : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private int _released;

        /// <summary>Creates a token bound to the semaphore slot it will release.</summary>
        /// <param name="semaphore">The semaphore this token holds one permit against.</param>
        public ReleaseToken(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        /// <summary>
        /// Releases the held permit exactly once - guarded so a caller that (incorrectly)
        /// disposes twice cannot over-release the semaphore and silently grant more concurrency
        /// than configured.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _semaphore.Release();
            }
        }
    }
}
