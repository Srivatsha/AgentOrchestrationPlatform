// File: ISessionCapacityGovernor.cs
// The per-target-system session-capacity governor component-technical-specification.md §6
// requires as its own bullet: "a semaphore, not an assumption of infinite scale) - this was
// flagged in the blueprint's scalability notes as the platform's real bottleneck, not compute."
// A separate interface (ISP) from ISessionProvider itself, since a future background
// health-check sweep or capacity dashboard needs to observe/adjust capacity without needing
// open/close capability - mirrors the same ISP split the spec's own SOLID text draws between
// ISessionOpener and ISessionHealthMonitor.

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

/// <summary>
/// Bounds the number of concurrently open sessions per target type using a real semaphore.
/// </summary>
public interface ISessionCapacityGovernor
{
    /// <summary>
    /// Attempts to immediately acquire one capacity slot for <paramref name="targetType"/>.
    /// Never blocks - a caller at capacity is expected to queue and retry at a higher level
    /// (per the Definition of Done: <c>SessionCapacityExceededException</c> causes the caller to
    /// queue and retry, never fail the run outright), not have this method itself queue.
    /// </summary>
    /// <param name="targetType">The target type to acquire capacity for.</param>
    /// <returns>
    /// A token that releases the slot when disposed. The caller must dispose it exactly once,
    /// normally from <c>ISessionProvider.CloseAsync</c>'s own cleanup.
    /// </returns>
    /// <exception cref="Domain.Exceptions.SessionCapacityExceededException">
    /// Thrown immediately if no slot is available for <paramref name="targetType"/> right now.
    /// </exception>
    IDisposable Acquire(string targetType);
}
