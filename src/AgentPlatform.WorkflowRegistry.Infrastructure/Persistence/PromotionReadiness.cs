// File: PromotionReadiness.cs
// Answers "could this version be promoted, and what credentials would it get?" for both the promote
// path and the read the Promote panel makes, so what the approver is shown and what is enforced
// cannot disagree.
//
// For agent.invoke nodes it also resolves, read-only and for the workflow's own tenant, what the Agent
// Catalog holds about each pinned agent version and its pinned tool versions, through the
// IAgentPinResolver port (the Catalog's read contracts, never its tables), and feeds that to the
// validator and the scope derivation.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>Shared promotion readiness check used by the promote path and the panel read.</summary>
internal static class PromotionReadiness
{
    /// <summary>
    /// Checks a graph for promotion.
    /// </summary>
    /// <param name="db">The Registry database context.</param>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="tenantId">The workflow's tenant, from the validated tenant context. Agent pins are resolved for this tenant only.</param>
    /// <param name="pinResolver">The port onto the Agent Catalog's read contracts.</param>
    /// <returns>The blocking issues and the credential scopes promotion would declare.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the agent versions the graph pins (same tenant only), and the connector operation availability of each toolkit.http node.
    /// 2. Validate the graph, including the pins and every derived credential scope against the allowed list.
    /// 3. Derive the scopes with the same pins, so the panel and the declared scopes agree.
    /// </remarks>
    public static async Task<PromotionCheck> CheckAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph, Guid tenantId, IAgentPinResolver pinResolver)
    {
        var allowed = await db.AllowedCredentialScopes.AsNoTracking()
            .Select(s => new { s.TargetType, s.ScopeName })
            .ToListAsync()
            .ConfigureAwait(false);

        var pins = await ResolveAgentPinsAsync(graph, tenantId, pinResolver).ConfigureAwait(false);

        // Read-only operations-catalog lookup for each toolkit.http node; an unreadable catalog throws, so promotion fails closed.
        var toolkitNodes = await pinResolver.ResolveToolkitNodesAsync(graph, CancellationToken.None).ConfigureAwait(false);

        var issues = PromotionGraphValidator.Validate(graph, allowed.Select(s => (s.TargetType, s.ScopeName)).ToList(), pins, toolkitNodes);
        var scopes = CredentialScopeDeriver.Derive(graph, pins)
            .OrderBy(s => s.TargetType, StringComparer.Ordinal)
            .ThenBy(s => s.ScopeName, StringComparer.Ordinal)
            .Select(s => new CredentialScopeUse(s.TargetType, s.ScopeName))
            .ToList();

        return new PromotionCheck(issues, scopes);
    }

    /// <summary>
    /// Reads the agent versions (and their tool versions) pinned by the graph's agent.invoke nodes, for one tenant, through the resolver port.
    /// </summary>
    /// <param name="graph">The graph whose nodes are inspected.</param>
    /// <param name="tenantId">The tenant that must own both the agent and every pinned tool.</param>
    /// <param name="resolver">The Registry's port onto the Agent Catalog.</param>
    /// <returns>The pins found, keyed by agent version id; null when the graph has no agent.invoke node. A version of another tenant is simply absent.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return null when there is no agent.invoke node (nothing to resolve).
    /// 2. Collect the literal GUIDs from the nodes' AgentVersionId properties (anything else is the validator's to refuse).
    /// 3. Ask the resolver for exactly those versions for this tenant.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, ResolvedAgentPin>?> ResolveAgentPinsAsync(WorkflowGraphDocument graph, Guid tenantId, IAgentPinResolver resolver)
    {
        if (graph.Nodes.All(n => n.NodeType != CredentialScopeDeriver.AgentInvokeNodeType))
        {
            return null;
        }

        var ids = graph.Nodes
            .Where(n => n.NodeType == CredentialScopeDeriver.AgentInvokeNodeType)
            .Select(n => n.Properties.TryGetValue("AgentVersionId", out var text) && Guid.TryParse(text, out var id) ? id : (Guid?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        if (ids.Count == 0)
        {
            return new Dictionary<Guid, ResolvedAgentPin>();
        }

        return await resolver.ResolveAsync(tenantId, ids, CancellationToken.None).ConfigureAwait(false);
    }
}
