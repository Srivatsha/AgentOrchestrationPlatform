// File: FakeSlaEscalationStore.cs
// An in-memory ISlaEscalationStore double for Application-layer unit tests
// (SlaMonitorSweepServiceTests).

namespace AgentPlatform.ApprovalsHitl.Tests.Fakes;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>One recorded escalation, for test assertions.</summary>
/// <param name="TaskId">The escalated task.</param>
/// <param name="EscalatedTo">Who it was escalated to.</param>
/// <param name="EscalatedAt">When.</param>
/// <param name="Reason">Why.</param>
public sealed record RecordedEscalation(ApprovalTaskId TaskId, UserId EscalatedTo, DateTimeOffset EscalatedAt, string Reason);

/// <summary>In-memory <see cref="ISlaEscalationStore"/> double.</summary>
public sealed class FakeSlaEscalationStore : ISlaEscalationStore
{
    /// <summary>Every escalation recorded so far, in order.</summary>
    public List<RecordedEscalation> Recorded { get; } = new();

    /// <inheritdoc />
    public Task RecordAsync(ApprovalTaskId taskId, UserId escalatedTo, DateTimeOffset escalatedAt, string reason)
    {
        Recorded.Add(new RecordedEscalation(taskId, escalatedTo, escalatedAt, reason));
        return Task.CompletedTask;
    }
}
