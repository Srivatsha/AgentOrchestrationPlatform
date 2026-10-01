// File: CapturingLogger.cs
// A minimal, real ILogger<T> that records every formatted log message (and its level) - used by
// WorkflowOrchestrationExternalEventTests.cs to assert that WorkflowOrchestration.OnEvent actually
// logs a warning for a genuinely unmatched/buffered external event, per this chunk's own revision
// cycle 1 fix - not just that the mechanism itself works silently. Mirrors
// AgentPlatform.AgentToolkit.Tests.TestDoubles.CapturingLogger<T>'s own precedent for this exact
// pattern (asserting on log CONTENT, not just behavior).

using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>An <see cref="ILogger{TCategoryName}"/> that appends every formatted message (with its level) to a list, for tests that need to assert on log content.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    /// <summary>Every (level, formatted message) pair logged so far, in order.</summary>
    public List<(LogLevel Level, string Message)> Entries { get; } = new();

    /// <summary>Not used by this fake - scopes are not tracked.</summary>
    /// <typeparam name="TState">The scope state type.</typeparam>
    /// <param name="state">The scope state.</param>
    /// <returns>A no-op disposable.</returns>
    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    /// <summary>Always returns true - every log level is captured.</summary>
    /// <param name="logLevel">The level being checked.</param>
    /// <returns><c>true</c>, always.</returns>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <summary>Formats and records the log message.</summary>
    /// <typeparam name="TState">The state type.</typeparam>
    /// <param name="logLevel">The log level this entry was logged at.</param>
    /// <param name="eventId">The event id (unused).</param>
    /// <param name="state">The log state.</param>
    /// <param name="exception">An optional exception (unused).</param>
    /// <param name="formatter">Formats <paramref name="state"/>/<paramref name="exception"/> into the final message text.</param>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>A no-op disposable returned by <see cref="BeginScope{TState}"/>.</summary>
    private sealed class NullScope : IDisposable
    {
        /// <summary>The single shared instance.</summary>
        public static readonly NullScope Instance = new();

        /// <summary>Does nothing.</summary>
        public void Dispose() { }
    }
}
