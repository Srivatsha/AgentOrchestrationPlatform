// File: the one IContextStore implementation this chunk ships - an in-memory, process-local
// store, sufficient for a single node's single turn sequence within one process's lifetime. A
// durable, restart-survivable backing store is explicitly out of this chunk's scope (see
// Application/Interfaces/IContextStore.cs's own header) - build-agent-runner-executor's
// integration point is where a durable implementation of this same port gets wired in, without
// any change to AgentHarnessService.

using System.Collections.Concurrent;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.Entities;

namespace AgentPlatform.AgentHarness.Infrastructure.ContextManagement;

/// <summary>An in-memory, process-local <see cref="IContextStore"/>, keyed by run/node pair.</summary>
public sealed class InMemoryContextStore : IContextStore
{
    /// <summary>The in-memory backing store, keyed by run/node pair — never survives past this process's lifetime.</summary>
    private readonly ConcurrentDictionary<(Guid RunId, string NodeId), AgentContext> _contexts = new();

    /// <summary>
    /// Retrieves the current in-memory context for the given run/node pair, creating an empty
    /// one on first access.
    /// </summary>
    /// <param name="runId">The orchestration run the context belongs to.</param>
    /// <param name="nodeId">The graph node the context belongs to.</param>
    /// <param name="tenantId">The owning tenant, used only when creating a new context.</param>
    /// <param name="ct">Cancellation token — unused, since this implementation performs no I/O.</param>
    /// <returns>The existing or newly created context.</returns>
    public Task<AgentContext> GetOrCreateAsync(Guid runId, string nodeId, Guid tenantId, CancellationToken ct)
    {
        var key = (runId, nodeId);
        var context = _contexts.GetOrAdd(key, _ => new AgentContext(runId, nodeId, tenantId));
        return Task.FromResult(context);
    }

    /// <summary>
    /// Replaces the stored context for its run/node pair with the given, updated context.
    /// </summary>
    /// <param name="context">The context to persist.</param>
    /// <param name="ct">Cancellation token — unused, since this implementation performs no I/O.</param>
    public Task SaveAsync(AgentContext context, CancellationToken ct)
    {
        _contexts[(context.RunId, context.NodeId)] = context;
        return Task.CompletedTask;
    }
}
