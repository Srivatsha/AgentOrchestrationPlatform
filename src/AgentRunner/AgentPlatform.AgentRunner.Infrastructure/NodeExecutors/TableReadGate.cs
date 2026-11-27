// File: TableReadGate.cs
// The process-wide concurrency gate of table reads (build-tabular-file-reading SE-T14, TF-C14). A singleton over a SemaphoreSlim sized from TabularFileReadingOptions (1 to 2, lower-only):
// at most that many file.read_table parses hold a 16 MiB plaintext at the same time in one Runner process. The wait (at most 60 s, configuration may only lower it) is OUTSIDE the parse
// deadline; a wait that expires makes the step FILE_UNAVAILABLE (Transient). The gate holds no file data and logs nothing.

using AgentPlatform.AgentRunner.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

/// <summary>Bounds the number of table reads that run at the same time in this process.</summary>
public sealed class TableReadGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore;
    private readonly TimeSpan _wait;

    /// <summary>Creates the gate.</summary>
    /// <param name="options">The table reading options (clamped here: concurrency 1 to 2, wait 1 to 60 seconds).</param>
    public TableReadGate(IOptions<TabularFileReadingOptions> options)
    {
        var value = options.Value;
        var slots = value.EffectiveConcurrentReads();
        _semaphore = new SemaphoreSlim(slots, slots);
        _wait = value.EffectiveGateWait();
        Slots = slots;
    }

    /// <summary>The number of concurrent reads this gate allows.</summary>
    public int Slots { get; }

    /// <summary>The slots free right now (for tests and diagnostics).</summary>
    public int Available => _semaphore.CurrentCount;

    /// <summary>Waits for a slot.</summary>
    /// <param name="cancellationToken">Cancellation of the caller.</param>
    /// <returns>True when a slot was taken (the caller must call <see cref="Release"/>), false when the wait expired.</returns>
    /// <remarks>Steps: wait on the semaphore for the configured time; a caller cancellation propagates as OperationCanceledException.</remarks>
    public Task<bool> WaitAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(_wait, cancellationToken);

    /// <summary>Gives a slot back.</summary>
    public void Release() => _semaphore.Release();

    /// <summary>Releases the semaphore.</summary>
    public void Dispose() => _semaphore.Dispose();
}
