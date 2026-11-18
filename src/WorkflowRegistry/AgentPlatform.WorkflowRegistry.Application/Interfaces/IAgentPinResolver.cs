// File: IAgentPinResolver.cs
// The Registry's port for "what does the Agent Catalog say about these pinned agent versions?". The
// promotion gate (PromotionGraphValidator), the credential-scope derivation and the Promote panel read all
// work from the ResolvedAgentPin facts this port returns, so the Registry depends on this interface and
// never on the Agent Catalog's tables or DbContext (component-technical-specification.md section 21, DIP).
// The implementation lives in WorkflowRegistry.Infrastructure over the Catalog's read contracts.

using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Resolves pinned agent versions (and their pinned tool versions) for one tenant.</summary>
public interface IAgentPinResolver
{
    /// <summary>
    /// Resolves the given agent versions for a tenant.
    /// </summary>
    /// <param name="tenantId">The workflow's tenant, from the validated tenant context. Passed explicitly; both the agent and every pinned tool must belong to it.</param>
    /// <param name="agentVersionIds">The agent version ids pinned by the graph.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pins found, keyed by agent version id. A version that does not exist, or belongs to another tenant, is simply absent.</returns>
    Task<IReadOnlyDictionary<Guid, ResolvedAgentPin>> ResolveAsync(Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves, read-only, the connector and operation availability each toolkit.http node of a graph names, from the operations
    /// catalog (platform built-in connectors only, fail closed).
    /// </summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One entry per toolkit.http node, keyed by node id; empty when the graph has none. An unreadable catalog throws (callers fail closed).</returns>
    Task<IReadOnlyDictionary<string, ToolkitNodeAvailability>> ResolveToolkitNodesAsync(Domain.Entities.WorkflowGraphDocument graph, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves the given tool versions for a tenant (build-run-tool-step: what a tool.run node pins), through the same Agent Catalog
    /// read contract and the same facts an agent's pinned tools are judged by.
    /// </summary>
    /// <param name="tenantId">The workflow's tenant, from the validated tenant context. Passed explicitly.</param>
    /// <param name="toolVersionIds">The tool version ids pinned by the graph's tool.run nodes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pins found, keyed by tool version id. A version that does not exist, or belongs to another tenant, is simply absent.</returns>
    Task<IReadOnlyDictionary<Guid, ResolvedToolPin>> ResolveToolVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken);
}
