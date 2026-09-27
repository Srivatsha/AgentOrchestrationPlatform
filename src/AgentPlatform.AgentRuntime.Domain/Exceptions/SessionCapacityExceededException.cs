// File: SessionCapacityExceededException.cs
// Thrown by ISessionProvider.OpenAsync per component-technical-specification.md §6's exact
// contract text when the target system's concurrent-session limit (the per-target-system
// semaphore governor) is already exhausted. Deliberately a distinct type from any transient
// I/O failure - a caller (Agent Runner/Executor) is expected to catch this one specifically and
// queue/retry, never treat it as a fatal run failure.

namespace AgentPlatform.AgentRuntime.Domain.Exceptions;

/// <summary>
/// Thrown when a target system's concurrent-session capacity is already exhausted at the
/// moment <c>OpenAsync</c> is called. Callers must queue and retry - this is a capacity signal,
/// never a permanent failure.
/// </summary>
public sealed class SessionCapacityExceededException : Exception
{
    /// <summary>The target type whose capacity was exhausted.</summary>
    public string TargetType { get; }

    /// <summary>The configured maximum concurrent sessions for <see cref="TargetType"/>.</summary>
    public int MaxConcurrentSessions { get; }

    /// <summary>
    /// Creates a <see cref="SessionCapacityExceededException"/> for the given target type.
    /// </summary>
    /// <param name="targetType">The target type whose capacity is exhausted.</param>
    /// <param name="maxConcurrentSessions">The configured concurrency ceiling that was hit.</param>
    public SessionCapacityExceededException(string targetType, int maxConcurrentSessions)
        : base($"Target type '{targetType}' is at its concurrent-session capacity ({maxConcurrentSessions}). Queue and retry.")
    {
        TargetType = targetType;
        MaxConcurrentSessions = maxConcurrentSessions;
    }
}
