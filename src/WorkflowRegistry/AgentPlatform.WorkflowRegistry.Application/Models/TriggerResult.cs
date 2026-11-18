// File: TriggerResult.cs
// The output ITrigger.EvaluateAsync returns, per component-technical-specification.md §4's LSP
// note: "every ITrigger must be safely callable by the scheduler even if misconfigured - it
// reports a fault via TriggerResult, it never throws into the scheduler loop." FireKey is what
// makes trigger evaluation idempotent (this chunk's Definition of Done): it is a value the
// trigger implementation derives deterministically from the due occurrence itself (e.g. a cron
// trigger's exact scheduled UTC instant), so two evaluations of the same due occurrence - across
// a scheduler restart or otherwise - always agree on the same FireKey, and ITriggerFireLedger's
// unique-constraint-backed insert is what turns "same FireKey" into "fire suppressed."

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>The outcome of one <see cref="Interfaces.ITrigger.EvaluateAsync"/> call.</summary>
public sealed class TriggerResult
{
    /// <summary>Whether the trigger determined it should fire (start a run) right now.</summary>
    public bool ShouldFire { get; private init; }

    /// <summary>A deterministic key identifying which "occurrence" fired, used to deduplicate
    /// repeated evaluations of the same occurrence. Required whenever <see cref="ShouldFire"/> is
    /// <c>true</c>.</summary>
    public string? FireKey { get; private init; }

    /// <summary>Whether evaluation itself failed (misconfiguration, failed authentication, a
    /// transient error) - reported here rather than thrown, per this component's LSP requirement.</summary>
    public bool Faulted { get; private init; }

    /// <summary>A human-readable description of the fault, set only when <see cref="Faulted"/> is <c>true</c>.</summary>
    public string? FaultMessage { get; private init; }

    /// <summary>Whether the occurrence was valid and due, but the run could not be started. Distinct
    /// from <see cref="Faulted"/>, which a webhook reports as an authentication failure: this caller
    /// authenticated fine and should simply retry.</summary>
    public bool RunStartFailed { get; private init; }

    /// <summary>Private - instances are only ever created through the <see cref="Fire"/>,
    /// <see cref="NotDue"/>, and <see cref="Fault"/> factory methods.</summary>
    private TriggerResult()
    {
    }

    /// <summary>Creates a result indicating the trigger is due to fire now.</summary>
    /// <param name="fireKey">A non-empty, deterministic key identifying this occurrence.</param>
    /// <returns>A <see cref="TriggerResult"/> with <see cref="ShouldFire"/> set.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fireKey"/> is null/whitespace.</exception>
    public static TriggerResult Fire(string fireKey)
    {
        if (string.IsNullOrWhiteSpace(fireKey))
        {
            throw new ArgumentException("A fire key is required whenever a trigger fires.", nameof(fireKey));
        }

        return new TriggerResult { ShouldFire = true, FireKey = fireKey };
    }

    /// <summary>Creates a result indicating the trigger evaluated cleanly but is not due to fire.</summary>
    /// <returns>A <see cref="TriggerResult"/> with <see cref="ShouldFire"/> unset.</returns>
    public static TriggerResult NotDue() => new() { ShouldFire = false };

    /// <summary>Creates a result reporting a fault (never throw this instead) - e.g. failed
    /// webhook authentication or an unparseable configuration.</summary>
    /// <param name="message">A human-readable description of what went wrong.</param>
    /// <returns>A <see cref="TriggerResult"/> with <see cref="Faulted"/> set.</returns>
    public static TriggerResult Fault(string message) => new() { Faulted = true, FaultMessage = message };

    /// <summary>Creates a result for a due occurrence that already started a run, so this call started nothing.</summary>
    /// <param name="fireKey">The occurrence that was already recorded.</param>
    /// <returns>A <see cref="TriggerResult"/> with <see cref="ShouldFire"/> unset and no fault.</returns>
    public static TriggerResult Duplicate(string fireKey) => new() { ShouldFire = false, FireKey = fireKey };

    /// <summary>Creates a result for a due occurrence whose run could not be started.</summary>
    /// <param name="fireKey">The occurrence that was attempted.</param>
    /// <returns>A <see cref="TriggerResult"/> with <see cref="RunStartFailed"/> set.</returns>
    public static TriggerResult StartFailed(string fireKey) => new() { ShouldFire = false, FireKey = fireKey, RunStartFailed = true };
}
