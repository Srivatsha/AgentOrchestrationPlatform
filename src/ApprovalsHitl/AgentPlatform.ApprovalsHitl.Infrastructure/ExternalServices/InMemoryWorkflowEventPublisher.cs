// File: InMemoryWorkflowEventPublisher.cs
// The real, testable, in-memory IWorkflowEventPublisher this chunk's dispatch brief specifically
// asked for in place of the real Durable Task Framework integration that doesn't exist yet - see
// IWorkflowEventPublisher.cs's own header for the full "integration point pending Tier 2.5"
// account. This is not a mock in a test project: it is a real, functional, thread-safe
// implementation any host can register today, and it is what
// ConcurrentResolveIntegrationTests/ApprovalTaskServiceTests use to PROVE ResolveAsync raises the
// correct event shape (RunId + TaskId + Decision), by recording every publish and exposing it for
// assertion. build-agent-runner-executor's own job, once it exists, is to add a second, real
// DurableTaskClient-backed implementation of this exact interface - a drop-in replacement, per the
// DIP boundary IWorkflowEventPublisher exists to provide.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using System.Collections.Concurrent;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>One recorded call to <see cref="InMemoryWorkflowEventPublisher.PublishApprovalResolvedAsync"/>.</summary>
/// <param name="RunId">The run the event was raised for.</param>
/// <param name="TaskId">The task that was resolved.</param>
/// <param name="Decision">The recorded decision.</param>
/// <param name="PublishedAt">When this publisher recorded the call (its own clock, for diagnostics only).</param>
public sealed record PublishedApprovalEvent(RunId RunId, ApprovalTaskId TaskId, ApprovalDecision Decision, DateTimeOffset PublishedAt);

/// <summary>
/// A real, thread-safe, in-memory <see cref="IWorkflowEventPublisher"/> - see this file's header
/// for what it does and does not prove.
/// </summary>
public sealed class InMemoryWorkflowEventPublisher : IWorkflowEventPublisher
{
    private readonly ConcurrentQueue<PublishedApprovalEvent> _published = new();
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the publisher.</summary>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    public InMemoryWorkflowEventPublisher(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Every event published so far, in publish order. Safe to enumerate concurrently with more publishes.</summary>
    public IReadOnlyCollection<PublishedApprovalEvent> Published => _published.ToArray();

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Record the event shape into a thread-safe queue - this is the real assertion surface
    ///    ResolveAsync's Definition of Done item ("correctly raises the external event") is
    ///    verified against, without depending on the real Durable Task Framework existing.
    /// </remarks>
    public Task PublishApprovalResolvedAsync(RunId runId, ApprovalTaskId taskId, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        _published.Enqueue(new PublishedApprovalEvent(runId, taskId, decision, _timeProvider.GetUtcNow()));
        return Task.CompletedTask;
    }
}
