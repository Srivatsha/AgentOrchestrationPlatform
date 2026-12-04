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
    /// 0. Build the allowed credential scopes: the platform list (registry.AllowedCredentialScopes) plus the workflow's tenant's own registered scopes (security.TenantCredentialScopes).
    /// 1. Resolve the agent versions the graph pins (same tenant only), and the connector operation availability of each toolkit.http node.
    /// 1b. Follow the delegate pins of the pinned agent versions (published, same tenant, at most 3 levels) and read the Active credential pair of each capability connection of every version reached.
    /// 2. Validate the graph, including the pins and every derived credential scope against the allowed list.
    /// 3. Derive the scopes with the same pins and pairs, so the panel and the declared scopes agree.
    /// </remarks>
    /// <param name="workflowId">The workflow being checked, so its project can decide which project tools a tool.run node may pin (null: treated as a workflow with no project).</param>
    public static async Task<PromotionCheck> CheckAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph, Guid tenantId, IAgentPinResolver pinResolver, Guid? workflowId = null)
    {
        var allowed = await db.AllowedCredentialScopes.AsNoTracking()
            .Select(s => new { s.TargetType, s.ScopeName })
            .ToListAsync()
            .ConfigureAwait(false);

        // build-browser-connection-wizard A3: a scope the workflow's OWN tenant registered by adding a login counts too (never another tenant's row). Parameterised raw SQL: the registry
        // context does not map the security schema, and the pair travels as one scalar column that is split on '|' (a valid target type or scope name never contains it).
        var tenantScopes = await db.Database
            .SqlQuery<string>($"SELECT TargetType + N'|' + ScopeName AS [Value] FROM security.TenantCredentialScopes WHERE TenantId = {tenantId}")
            .ToListAsync()
            .ConfigureAwait(false);
        allowed.AddRange(tenantScopes
            .Select(pair => pair.Split('|', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => new { TargetType = parts[0], ScopeName = parts[1] }));

        var pins = await ResolveAgentPinsAsync(graph, tenantId, pinResolver).ConfigureAwait(false);

        // Agents as tools: follow the pinned delegate versions (at most 3 levels below the step) and read the Active credential pair of every capability connection on the way.
        pins = await ResolveDelegateClosureAsync(pins, tenantId, pinResolver).ConfigureAwait(false);
        var capabilityPairs = await ResolveCapabilityPairsAsync(db, pins, tenantId).ConfigureAwait(false);

        // Read-only operations-catalog lookup for each toolkit.http node; an unreadable catalog throws, so promotion fails closed.
        var toolkitNodes = await pinResolver.ResolveToolkitNodesAsync(graph, CancellationToken.None).ConfigureAwait(false);

        // tool.run nodes (build-run-tool-step): the pinned tool versions, read for this tenant through the same Catalog contract, and the workflow's own project.
        var toolRunPins = await ResolveToolRunPinsAsync(graph, tenantId, pinResolver).ConfigureAwait(false);
        var workflowProjectId = workflowId is { } id && toolRunPins is not null
            ? await db.ActiveWorkflowDefinitions.AsNoTracking().Where(d => d.WorkflowId == id).Select(d => d.ProjectId).SingleOrDefaultAsync().ConfigureAwait(false)
            : null;

        var mailboxPairs = await ResolveMailboxPairsAsync(db, graph, tenantId).ConfigureAwait(false);

        // build-queue-dispatch (QD-A10): the queues the graph's queue steps name that exist in the workflow's OWN tenant and project (parameterised read; the registry context does not map the queues schema).
        var queuesOfProject = await ResolveProjectQueuesAsync(db, graph, tenantId, workflowId).ConfigureAwait(false);

        var issues = PromotionGraphValidator.Validate(graph, allowed.Select(s => (s.TargetType, s.ScopeName)).ToList(), pins, toolkitNodes, toolRunPins, workflowProjectId, mailboxPairs, queuesOfProject, capabilityPairs);
        var scopes = CredentialScopeDeriver.Derive(graph, pins, toolRunPins, mailboxPairs, capabilityPairs)
            .OrderBy(s => s.TargetType, StringComparer.Ordinal)
            .ThenBy(s => s.ScopeName, StringComparer.Ordinal)
            .Select(s => new CredentialScopeUse(s.TargetType, s.ScopeName))
            .ToList();

        return new PromotionCheck(issues, scopes);
    }

    /// <summary>Finds which of the queues named by the graph's queue steps exist in the workflow's own tenant and project.</summary>
    /// <param name="db">The registry context (its connection also reaches the queues schema).</param>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="tenantId">The workflow's tenant.</param>
    /// <param name="workflowId">The workflow (its project decides which queues count).</param>
    /// <returns>The queue ids found; an empty list when the graph names none, the workflow has no project, or none exist.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Collect the well-formed QueueId GUIDs of queue.add_item and queue.read_items nodes; none means nothing to look up.
    /// 2. Read the workflow's project; a workflow without one has no queues.
    /// 3. Select, one parameterised query per id, the queues of that tenant AND project.
    /// </remarks>
    private static async Task<IReadOnlyCollection<Guid>> ResolveProjectQueuesAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph, Guid tenantId, Guid? workflowId)
    {
        var ids = graph.Nodes
            .Where(n => n.NodeType is "queue.add_item" or "queue.read_items")
            .Select(n => n.Properties.TryGetValue("QueueId", out var text) && Guid.TryParseExact(text?.Trim(), "D", out var id) ? id : (Guid?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .Take(50)
            .ToList();
        if (ids.Count == 0 || workflowId is not { } wid)
        {
            return Array.Empty<Guid>();
        }

        var projectId = await db.ActiveWorkflowDefinitions.AsNoTracking().Where(d => d.WorkflowId == wid).Select(d => d.ProjectId).SingleOrDefaultAsync().ConfigureAwait(false);
        if (projectId is not { } project)
        {
            return Array.Empty<Guid>();
        }

        var found = new List<Guid>();
        foreach (var queueId in ids)
        {
            var hit = await db.Database
                .SqlQuery<Guid>($"SELECT QueueId AS [Value] FROM queues.WorkQueues WHERE QueueId = {queueId} AND TenantId = {tenantId} AND ProjectId = {project}")
                .ToListAsync()
                .ConfigureAwait(false);
            found.AddRange(hit);
        }

        return found;
    }

    /// <summary>Resolves the agent versions reachable from the pinned ones through delegate pins, level by level, up to the hard maximum depth.</summary>
    /// <param name="roots">The pins the graph's agent nodes resolved; null when there are none.</param>
    /// <param name="tenantId">The workflow's tenant; a version of another tenant is simply absent.</param>
    /// <param name="resolver">The Registry's port onto the Agent Catalog's read contracts.</param>
    /// <returns>The roots plus every delegate version found (null when the roots were null).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Start from the roots (level 0); collect their delegate ids that are not yet resolved.
    /// 2. Resolve those for the tenant (never widening beyond the pinned graph), add them, and repeat for the delegates of the delegates, for at most 3 levels below the roots.
    /// 3. An unresolved id is skipped, and a repeat or cycle is resolved once, so the walk always ends.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, ResolvedAgentPin>?> ResolveDelegateClosureAsync(IReadOnlyDictionary<Guid, ResolvedAgentPin>? roots, Guid tenantId, IAgentPinResolver resolver)
    {
        if (roots is null || roots.Count == 0)
        {
            return roots;
        }

        var all = new Dictionary<Guid, ResolvedAgentPin>(roots);
        var attempted = new HashSet<Guid>(roots.Keys);
        var level = roots.Values.ToList();
        for (var depth = 1; depth <= AgentScopeCollector.HardMaxDepth; depth++)
        {
            var ids = AgentScopeCollector.DelegatesOf(level).Where(attempted.Add).ToList();
            if (ids.Count == 0)
            {
                break;
            }

            var found = await resolver.ResolveAsync(tenantId, ids, CancellationToken.None).ConfigureAwait(false);
            level = new List<ResolvedAgentPin>();
            foreach (var pin in found.Values)
            {
                all[pin.AgentVersionId] = pin;
                level.Add(pin);
            }
        }

        return all;
    }

    /// <summary>Reads the Active credential pair of every connection the resolved agent versions' capabilities name, for the workflow's own tenant.</summary>
    /// <param name="db">The Registry database context (its connection reads the platform database).</param>
    /// <param name="pins">The resolved pinned graph (roots and delegates); null when none.</param>
    /// <param name="tenantId">The workflow's tenant; a connection of another tenant is simply absent.</param>
    /// <returns>The pairs keyed by connection id; null when no capability names a connection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Collect the distinct connection ids of every capability declaration of the pins.
    /// 2. Read each through the same parameterised query as a mailbox connection (non-archived, Active revision, pair present).
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>?> ResolveCapabilityPairsAsync(WorkflowRegistryDbContext db, IReadOnlyDictionary<Guid, ResolvedAgentPin>? pins, Guid tenantId)
    {
        var ids = (pins?.Values ?? Enumerable.Empty<ResolvedAgentPin>())
            .SelectMany(p => p.CapabilityConnectionIds ?? Array.Empty<Guid>())
            .Distinct()
            .ToList();
        if (ids.Count == 0)
        {
            return null;
        }

        return await ReadConnectionPairsAsync(db, ids, tenantId).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the Active credential pair of each mailbox connection the graph's email.send nodes name (build-send-email-step), for the workflow's own tenant only.
    /// </summary>
    /// <param name="db">The Registry database context (its connection reads the platform database).</param>
    /// <param name="graph">The graph whose nodes are inspected.</param>
    /// <param name="tenantId">The workflow's tenant, from the validated tenant context; a connection of another tenant is simply absent.</param>
    /// <returns>The pairs keyed by connection id; null when the graph has no email.send node.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return null when there is no email.send node. Collect the literal GUIDs of the nodes' ConnectionId properties.
    /// 2. For each id, one parameterised read-only query: the non-archived connection of the tenant, its Active revision's credential pair. The registry context does not map the connectors schema, so
    ///    raw SQL is used exactly as for security.TenantCredentialScopes above; the pair travels as one scalar column split on '|'.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>?> ResolveMailboxPairsAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph, Guid tenantId)
    {
        var nodes = graph.Nodes.Where(n => n.NodeType == CredentialScopeDeriver.EmailSendNodeType).ToList();
        if (nodes.Count == 0)
        {
            return null;
        }

        var ids = nodes
            .Select(n => n.Properties.TryGetValue("ConnectionId", out var text) && Guid.TryParse(text, out var id) ? id : (Guid?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        return await ReadConnectionPairsAsync(db, ids, tenantId).ConfigureAwait(false);
    }

    /// <summary>Reads the Active credential pair of each of the given connections of one tenant.</summary>
    /// <param name="db">The Registry database context.</param>
    /// <param name="connectionIds">The connection ids to read.</param>
    /// <param name="tenantId">The tenant; a connection of another tenant is simply absent.</param>
    /// <returns>The pairs found, keyed by connection id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each id, one parameterised read-only query: the non-archived connection of the tenant, its Active revision's credential pair (the registry context does not map the connectors schema, so raw SQL is used).
    /// 2. The pair travels as one scalar column split on '|'.
    /// </remarks>
    private static async Task<Dictionary<Guid, (string TargetType, string ScopeName)>> ReadConnectionPairsAsync(WorkflowRegistryDbContext db, IReadOnlyCollection<Guid> connectionIds, Guid tenantId)
    {
        var pairs = new Dictionary<Guid, (string TargetType, string ScopeName)>();
        foreach (var connectionId in connectionIds)
        {
            var rows = await db.Database
                .SqlQuery<string>($@"SELECT r.CredentialTargetType + N'|' + r.CredentialScopeName AS [Value]
FROM connectors.Connections c
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.TenantId = c.TenantId AND r.RevisionId = c.ActiveRevisionId AND r.Status = N'Active'
WHERE c.TenantId = {tenantId} AND c.ConnectionId = {connectionId} AND c.ArchivedAt IS NULL AND r.CredentialTargetType IS NOT NULL AND r.CredentialScopeName IS NOT NULL")
                .ToListAsync()
                .ConfigureAwait(false);
            var parts = rows.FirstOrDefault()?.Split('|', 2);
            if (parts is { Length: 2 })
            {
                pairs[connectionId] = (parts[0], parts[1]);
            }
        }

        return pairs;
    }

    /// <summary>
    /// Reads the tool versions pinned by the graph's tool.run nodes, for one tenant, through the resolver port.
    /// </summary>
    /// <param name="graph">The graph whose nodes are inspected.</param>
    /// <param name="tenantId">The tenant that must own every pinned tool.</param>
    /// <param name="resolver">The Registry's port onto the Agent Catalog.</param>
    /// <returns>The pins found, keyed by tool version id; null when the graph has no tool.run node.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return null when there is no tool.run node (nothing to resolve).
    /// 2. Collect the literal GUIDs from the nodes' ToolVersionId properties (anything else is the validator's to refuse).
    /// 3. Ask the resolver for exactly those versions for this tenant.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, ResolvedToolPin>?> ResolveToolRunPinsAsync(WorkflowGraphDocument graph, Guid tenantId, IAgentPinResolver resolver)
    {
        var nodes = graph.Nodes.Where(n => n.NodeType == CredentialScopeDeriver.ToolRunNodeType).ToList();
        if (nodes.Count == 0)
        {
            return null;
        }

        var ids = nodes
            .Select(n => n.Properties.TryGetValue("ToolVersionId", out var text) && Guid.TryParse(text, out var id) ? id : (Guid?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        return ids.Count == 0 ? new Dictionary<Guid, ResolvedToolPin>() : await resolver.ResolveToolVersionsAsync(tenantId, ids, CancellationToken.None).ConfigureAwait(false);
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
        // build-router-step (17.1a): a Router pins an agent version too; its pin is resolved the same way (it adds no credential scope: RouterRules refuses an agent with tools).
        static bool PinsAnAgent(GraphNode n) => n.NodeType == CredentialScopeDeriver.AgentInvokeNodeType || n.NodeType == RouterRules.RouterNodeType;
        if (!graph.Nodes.Any(PinsAnAgent))
        {
            return null;
        }

        var ids = graph.Nodes
            .Where(PinsAnAgent)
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
