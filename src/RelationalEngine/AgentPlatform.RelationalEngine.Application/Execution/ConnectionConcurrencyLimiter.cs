// File: ConnectionConcurrencyLimiter.cs
// Bounds concurrent calls per connection within one Runner process (threat model R23, T35). At most MaxPerConnection calls hold a slot for one
// connection id; a call above the limit waits up to the configured time (5 s) and then fails CONNECTION_BUSY, never queued unbounded. One semaphore
// per connection id is kept for the process lifetime (the number of connections is small and bounded by tenant configuration).

using System.Collections.Concurrent;

namespace AgentPlatform.RelationalEngine.Application.Execution;

/// <summary>A per-connection concurrency gate.</summary>
public sealed class ConnectionConcurrencyLimiter
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _slots = new();
    private readonly int _maxPerConnection;
    private readonly TimeSpan _wait;

    /// <summary>Creates the limiter.</summary>
    /// <param name="maxPerConnection">Concurrent calls per connection (at least 1).</param>
    /// <param name="wait">How long a call waits for a slot.</param>
    public ConnectionConcurrencyLimiter(int maxPerConnection, TimeSpan wait)
    {
        _maxPerConnection = Math.Max(1, maxPerConnection);
        _wait = wait;
    }

    /// <summary>Tries to take a slot for a connection.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation of the wait.</param>
    /// <returns>A lease to dispose when the call ends, or null when no slot freed up within the wait (CONNECTION_BUSY).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Get or create the connection's semaphore.
    /// 2. Wait for a slot up to the configured time; on timeout return null.
    /// 3. Return a lease that releases the slot exactly once.
    /// </remarks>
    public async Task<IDisposable?> TryAcquireAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var semaphore = _slots.GetOrAdd(connectionId, _ => new SemaphoreSlim(_maxPerConnection, _maxPerConnection));
        return await semaphore.WaitAsync(_wait, cancellationToken).ConfigureAwait(false) ? new Lease(semaphore) : null;
    }

    /// <summary>Releases a slot once.</summary>
    private sealed class Lease : IDisposable
    {
        private SemaphoreSlim? _semaphore;

        public Lease(SemaphoreSlim semaphore) => _semaphore = semaphore;

        /// <summary>Releases the slot; further calls do nothing.</summary>
        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }
}
