// File: AgentDelegateCatalog.cs
// build-agents-as-tools (queue step 17.1b-1). The read side of "agents this agent may call": the picker list, a version's pinned delegates with their contract fields, and the Agent Cards the
// Runner offers as tools. Every read is tenant-filtered in SQL by IDelegationGraphReader; the routes check project access first (this class holds no caller or permission logic, like
// AgentCatalogReader). Each entry says whether it is callable now and, if not, why (the read-only rule and the other pin rules), so the Console can grey it with the reason.
// A card is built only from a Published, schema-complete version and never carries a prompt, a tool, a connection or a secret.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Lists callable agents, shows a version's delegates and builds Agent Cards.</summary>
public sealed class AgentDelegateCatalog : IAgentDelegateCatalog
{
    /// <summary>The most picker rows returned (the list is capped, newest versions of each agent first within a name).</summary>
    public const int MaxPickerRows = 200;

    private readonly IDelegationGraphReader _graph;
    private readonly IDelegationValidator _validator;

    /// <summary>Creates the catalog.</summary>
    /// <param name="graph">Loads nodes and candidates (tenant-filtered).</param>
    /// <param name="validator">Judges each candidate with the pin rules.</param>
    public AgentDelegateCatalog(IDelegationGraphReader graph, IDelegationValidator validator)
    {
        _graph = graph;
        _validator = validator;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the published, schema-complete candidates reachable from the caller agent's project (tenant-wide agents, plus that project's), capped.
    /// 2. Judge each as a callee (self, reach, read-only over its whole graph).
    /// 3. Return callable entries first, then refused ones with the reason, each group in the reader's order (name, newest version first).
    /// </remarks>
    public async Task<IReadOnlyList<AgentDelegateInfo>> ListCallableAsync(Guid tenantId, Guid? callerAgentId, Guid? callerProjectId, CancellationToken cancellationToken)
    {
        var candidates = await _graph.ListCandidatesAsync(tenantId, callerProjectId, MaxPickerRows, cancellationToken).ConfigureAwait(false);
        var evaluations = await _validator.EvaluateAsync(tenantId, callerAgentId, callerProjectId, candidates.Select(c => c.VersionId).ToArray(), cancellationToken).ConfigureAwait(false);
        var byId = evaluations.ToDictionary(e => e.VersionId);
        return candidates
            .Select(c => ToInfo(c, byId[c.VersionId].Refusal))
            .OrderBy(i => i.IsCallable ? 0 : 1)
            .ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the version in the tenant; a missing or foreign one gives an empty list.
    /// 2. Load its pinned versions and judge each as a callee of this version's agent and project.
    /// 3. Return one entry per pin, in the version's pin order.
    /// </remarks>
    public async Task<IReadOnlyList<AgentDelegateInfo>> GetDelegatesAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken)
    {
        var self = (await _graph.LoadNodesAsync(tenantId, new[] { agentVersionId }, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (self is null || self.Delegates.Count == 0)
        {
            return Array.Empty<AgentDelegateInfo>();
        }

        var evaluations = await _validator.EvaluateAsync(tenantId, self.AgentId, self.ProjectId, self.Delegates, cancellationToken).ConfigureAwait(false);
        return evaluations
            .Where(e => e.Node is not null)
            .Select(e => ToInfo(e.Node!, e.Refusal))
            .ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the named versions in the tenant.
    /// 2. Build a card from each that is Published, whose agent is not archived, and schema-complete (AgentCard.TryBuild rules); skip the rest (the lead then fails to load before any model call, as for a tool pin).
    /// </remarks>
    public async Task<IReadOnlyList<AgentCard>> GetCardsAsync(Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, CancellationToken cancellationToken)
    {
        if (agentVersionIds.Count == 0)
        {
            return Array.Empty<AgentCard>();
        }

        var nodes = await _graph.LoadNodesAsync(tenantId, agentVersionIds, cancellationToken).ConfigureAwait(false);
        return nodes
            .Where(n => n.Status == DefinitionStatus.Published && !n.IsAgentArchived && !string.IsNullOrWhiteSpace(n.InputSchemaJson) && !string.IsNullOrWhiteSpace(n.OutputSchemaJson))
            .Select(n => AgentCard.Create(n.AgentId, n.VersionId, n.AgentName, n.VersionNumber, n.Kind, n.Description, n.InputSchemaJson!, n.OutputSchemaJson!))
            .ToArray();
    }

    /// <summary>Maps a node and its refusal to a picker entry.</summary>
    /// <param name="node">The callee.</param>
    /// <param name="refusal">Why it is not callable, or null.</param>
    /// <returns>The entry.</returns>
    private static AgentDelegateInfo ToInfo(DelegationNode node, DelegateRefusal? refusal) => new(
        node.VersionId, node.AgentId, node.AgentName, node.VersionNumber, node.Kind, node.Description, node.ProjectId,
        node.InputSchemaJson, node.OutputSchemaJson, refusal is null, refusal?.Code, refusal?.Message);
}
