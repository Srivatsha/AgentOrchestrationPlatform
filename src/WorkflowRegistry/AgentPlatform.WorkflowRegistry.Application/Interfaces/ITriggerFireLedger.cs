// File: ITriggerFireLedger.cs
// The idempotency mechanism behind this chunk's Definition of Done: "Trigger evaluation is
// idempotent - a scheduler restart re-firing a cron trigger must not double-start a run." Backed
// by a real table (registry.TriggerFireLog, see this interface's Infrastructure implementation's
// file header) rather than an in-memory set, specifically because an in-memory guard is exactly
// what a process restart would wipe - the one failure mode this requirement exists to rule out.
// The insert-first-then-act shape is the "conditional update, never read-then-write" concurrency
// discipline: a unique constraint violation on the second insert IS the concurrency guard, not a
// prior SELECT this code has to trust hasn't gone stale.

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Durable, restart-safe record of which trigger occurrences have already fired.</summary>
public interface ITriggerFireLedger
{
    /// <summary>
    /// Atomically records that a trigger occurrence is about to fire, succeeding only the first
    /// time a given (trigger, fire key) pair is recorded.
    /// </summary>
    /// <param name="triggerId">The trigger that fired.</param>
    /// <param name="fireKey">The deterministic key identifying this occurrence (see
    /// <see cref="Models.TriggerResult"/>'s file header).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    /// <returns><c>true</c> if this call recorded a new entry (the caller should proceed to start
    /// a run); <c>false</c> if this exact occurrence was already recorded by a prior call (the
    /// caller must not start a second run).</returns>
    Task<bool> TryRecordFireAsync(Domain.ValueObjects.TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a recorded occurrence whose run could not be started, so a retry of it can start the
    /// run instead of being suppressed as a duplicate of something that never happened.
    /// </summary>
    /// <param name="triggerId">The trigger that fired.</param>
    /// <param name="fireKey">The occurrence to release.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    Task ReleaseFireAsync(Domain.ValueObjects.TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default);
}
