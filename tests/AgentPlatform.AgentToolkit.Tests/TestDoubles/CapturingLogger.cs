// File: CapturingLogger.cs
// A minimal, real ILogger<T> that records every formatted log message - used to assert on log
// CONTENT (specifically, that a rejection log line never contains a leaked secret), which no
// prior test in this suite did until the security-agent review's blocking finding on
// OutboundUrlAllowlistPolicy's logging required proving the fix for real, not just by inspection.

using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Tests.TestDoubles;

/// <summary>An <see cref="ILogger{TCategoryName}"/> that appends every formatted message to a list, for tests that need to assert on log content rather than just call counts.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    /// <summary>Every formatted message logged so far, in order.</summary>
    public List<string> Messages { get; } = new();

    /// <summary>Not used by this fake — scopes are not tracked.</summary>
    /// <typeparam name="TState">The scope state type.</typeparam>
    /// <param name="state">The scope state.</param>
    /// <returns>A no-op disposable.</returns>
    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    /// <summary>Always returns true — every log level is captured.</summary>
    /// <param name="logLevel">The level being checked.</param>
    /// <returns><c>true</c>, always.</returns>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <summary>Formats and records the log message.</summary>
    /// <typeparam name="TState">The state type.</typeparam>
    /// <param name="logLevel">The log level (not recorded — only the formatted message matters to these tests).</param>
    /// <param name="eventId">The event id (unused).</param>
    /// <param name="state">The log state.</param>
    /// <param name="exception">An optional exception (unused).</param>
    /// <param name="formatter">Formats <paramref name="state"/>/<paramref name="exception"/> into the final message text.</param>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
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
