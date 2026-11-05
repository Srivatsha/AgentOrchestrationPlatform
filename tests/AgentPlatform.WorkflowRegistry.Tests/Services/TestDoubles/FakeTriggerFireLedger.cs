// File: FakeTriggerFireLedger.cs
// An in-memory ITriggerFireLedger double - a HashSet-backed stand-in for the real
// unique-constraint-backed table. Deliberately NOT reset between calls within a test (a fresh
// instance simulates a genuinely empty ledger, e.g. "before any trigger has ever fired"; reusing
// the same instance across two TriggerSchedulerService.RunPollingCycleAsync calls simulates two
// poll cycles against the same durable ledger, which is exactly what proves idempotency without
// needing a real database for this particular unit test).

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Tests.Services.TestDoubles;

/// <summary>In-memory <see cref="ITriggerFireLedger"/> test double, backed by a <see cref="HashSet{T}"/>.</summary>
public sealed class FakeTriggerFireLedger : ITriggerFireLedger
{
    /// <summary>Every (TriggerId, FireKey) pair recorded so far.</summary>
    private readonly HashSet<(Guid, string)> _recorded = new();

    /// <inheritdoc />
    public Task<bool> TryRecordFireAsync(TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(_recorded.Add((triggerId.Value, fireKey)));

    /// <inheritdoc />
    public Task ReleaseFireAsync(TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default)
    {
        _recorded.Remove((triggerId.Value, fireKey));
        return Task.CompletedTask;
    }
}
