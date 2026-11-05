// File: FakeWorkflowRunTrigger.cs
// An in-memory IWorkflowRunTrigger double that just counts calls - lets tests assert exactly how
// many times a run was actually started, which is the whole point of the idempotency guarantee.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Tests.Services.TestDoubles;

/// <summary>In-memory <see cref="IWorkflowRunTrigger"/> test double that records every call it receives.</summary>
public sealed class FakeWorkflowRunTrigger : IWorkflowRunTrigger
{
    /// <summary>Every call this fake has received so far, in order.</summary>
    private readonly List<(WorkflowId WorkflowId, EnvironmentName Environment, TriggerId TriggerId)> _calls = new();

    /// <summary>Every call this fake has received so far, in order.</summary>
    public IReadOnlyList<(WorkflowId WorkflowId, EnvironmentName Environment, TriggerId TriggerId)> Calls => _calls;

    /// <summary>When true, the next start fails the way the real trigger does when the Gateway refuses or is down.</summary>
    public bool FailNextStart { get; set; }

    /// <inheritdoc />
    public Task StartRunAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default)
    {
        _calls.Add((workflowId, environment, triggerId));
        if (FailNextStart)
        {
            FailNextStart = false;
            throw new HttpRequestException("simulated Gateway refusal");
        }

        return Task.CompletedTask;
    }
}
