// File: the append/read half of context management, kept separate from IContextCompactor per
// §8's own ISP bullet ("IContextStore (append/read turns) is separate from IContextCompactor
// (reduce turns) - a component that only needs to log history doesn't depend on compaction
// logic"). This chunk ships one implementation (an in-memory store, see
// Infrastructure/ContextManagement/InMemoryContextStore.cs) sufficient for a single node's
// single turn sequence; a durable, cross-process-restart-safe backing store is
// build-agent-runner-executor's integration concern, swappable behind this same port without
// touching AgentHarnessService.

using AgentPlatform.AgentHarness.Domain.Entities;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>Persists and retrieves one node's agent turn-sequence context, independent of any compaction strategy.</summary>
public interface IContextStore
{
    /// <summary>
    /// Retrieves the current context for a run/node pair, or an empty context if none exists yet.
    /// </summary>
    /// <param name="runId">The orchestration run the context belongs to.</param>
    /// <param name="nodeId">The graph node the context belongs to.</param>
    /// <param name="tenantId">The owning tenant, used only if a new, empty context must be created.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The existing or newly created <see cref="AgentContext"/>.</returns>
    Task<AgentContext> GetOrCreateAsync(Guid runId, string nodeId, Guid tenantId, CancellationToken ct);

    /// <summary>
    /// Persists the given context as the current state for its run/node pair, replacing whatever
    /// was stored previously (an appended turn, a compaction pass, or both).
    /// </summary>
    /// <param name="context">The context to persist.</param>
    /// <param name="ct">Cancellation token.</param>
    Task SaveAsync(AgentContext context, CancellationToken ct);
}
