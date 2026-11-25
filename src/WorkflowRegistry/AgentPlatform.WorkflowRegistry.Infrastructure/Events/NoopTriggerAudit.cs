// File: NoopTriggerAudit.cs
// The default ITriggerAudit for a host that has not wired the platform audit (a test host, a tool). It records nothing, on purpose and visibly: the Platform API replaces it
// with the real adapter over IAuditWriter (PlatformApi/QueueConsumerAudit.cs), registered after AddWorkflowRegistry so the host's registration wins. Registered with TryAdd,
// so it never overrides a real one.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Events;

/// <summary>An <see cref="ITriggerAudit"/> that writes nothing (hosts without the platform audit).</summary>
public sealed class NoopTriggerAudit : ITriggerAudit
{
    /// <inheritdoc />
    public Task RecordAsync(TriggerAuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
