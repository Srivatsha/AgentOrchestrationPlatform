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
}
