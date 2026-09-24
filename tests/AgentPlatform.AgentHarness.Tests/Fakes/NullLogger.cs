// File: a tiny, real (not framework-provided) ILogger<T> that discards everything - used
// wherever a test needs to satisfy AgentHarnessService's/SlidingWindowContextCompactor's logger
// dependency without pulling in a logging provider package just for tests.

using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentHarness.Tests.Fakes;

/// <summary>A no-op <see cref="ILogger{TCategoryName}"/> for tests that don't assert on logging.</summary>
/// <typeparam name="T">The logger's category type.</typeparam>
public sealed class NullTestLogger<T> : ILogger<T>
{
    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => false;

    /// <inheritdoc/>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        // Intentionally discarded — see this file's header.
    }
}
