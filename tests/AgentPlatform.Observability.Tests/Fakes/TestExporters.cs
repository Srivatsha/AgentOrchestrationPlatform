// File: TestExporters.cs
// Test doubles for ITelemetryExporter used across this project's test classes.
// Grouped in one file since each is a few lines and they exist purely to exercise
// FireAndForgetDispatcher's exception-isolation guarantee and to let a test inspect
// what was actually about to be exported.

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Tests.Fakes;

/// <summary>
/// An <see cref="ITelemetryExporter"/> that throws synchronously - i.e. before ever
/// returning a Task - rather than returning a faulted Task. This is the realistic,
/// easy-to-get-wrong failure shape: an exporter implementation that isn't itself
/// written with the <c>async</c> keyword and just throws outright.
/// </summary>
public sealed class SyncThrowingExporter : ITelemetryExporter
{
    /// <summary>Always throws, without ever constructing a Task.</summary>
    /// <param name="span">Ignored.</param>
    /// <param name="cancellationToken">Ignored.</param>
    /// <returns>Never returns - always throws.</returns>
    /// <exception cref="InvalidOperationException">Always.</exception>
    public Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("SyncThrowingExporter always fails, synchronously, before returning a Task.");
}

/// <summary>
/// An <see cref="ITelemetryExporter"/> that fails asynchronously - it returns a real,
/// pending Task first, which later faults.
/// </summary>
public sealed class AsyncThrowingExporter : ITelemetryExporter
{
    /// <summary>Always faults, after a short asynchronous delay.</summary>
    /// <param name="span">Ignored.</param>
    /// <param name="cancellationToken">Passed through to the internal delay.</param>
    /// <returns>A task that always faults.</returns>
    /// <exception cref="InvalidOperationException">Always, once the returned task completes.</exception>
    public async Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default)
    {
        await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException("AsyncThrowingExporter always fails, after its Task has already started.");
    }
}

/// <summary>
/// An <see cref="ITelemetryExporter"/> that records every span it receives, so a test
/// can assert on exactly what would have been exported (e.g. that content was redacted).
/// </summary>
public sealed class CapturingExporter : ITelemetryExporter
{
    private readonly List<TelemetrySpanRecord> _received = [];
    private readonly SemaphoreSlim _signal = new(0);

    /// <summary>Every span this exporter has received so far, in receipt order.</summary>
    public IReadOnlyList<TelemetrySpanRecord> Received => _received;

    /// <summary>Records <paramref name="span"/> and signals any waiter.</summary>
    /// <param name="span">The span to record.</param>
    /// <param name="cancellationToken">Ignored.</param>
    /// <returns>An already-completed task.</returns>
    public Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default)
    {
        lock (_received)
        {
            _received.Add(span);
        }

        _signal.Release();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Waits until at least one span has been received, or the timeout elapses.
    /// </summary>
    /// <param name="timeout">How long to wait before giving up.</param>
    /// <returns>True if a span arrived within the timeout.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Because exports happen fire-and-forget on background tasks, a test can't
    ///    just call ExportAsync's caller and immediately inspect Received - this
    ///    gives the test a real (short) wait instead of an arbitrary sleep.
    /// </remarks>
    public Task<bool> WaitForAnyAsync(TimeSpan timeout) => _signal.WaitAsync(timeout);
}
