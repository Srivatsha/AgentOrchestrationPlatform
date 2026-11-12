// File: PromotionReadiness.cs
// Answers "could this version be promoted, and what credentials would it get?" for both the promote
// path and the read the Promote panel makes, so what the approver is shown and what is enforced
// cannot disagree.
//
// For agent.invoke nodes it also resolves, read-only and for the workflow's own tenant, what the Agent
// Catalog holds about each pinned agent version and its pinned tool versions (agents.* tables, read
// through the Registry's own connection), and feeds that to the validator and the scope derivation.

using System.Data;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using Microsoft.Data.SqlClient;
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
    /// <returns>The blocking issues and the credential scopes promotion would declare.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the agent versions the graph pins (same tenant only).
    /// 2. Validate the graph, including the pins and every derived credential scope against the allowed list.
    /// 3. Derive the scopes with the same pins, so the panel and the declared scopes agree.
    /// </remarks>
    public static async Task<PromotionCheck> CheckAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph, Guid tenantId)
    {
        var allowed = await db.AllowedCredentialScopes.AsNoTracking()
            .Select(s => new { s.TargetType, s.ScopeName })
            .ToListAsync()
            .ConfigureAwait(false);

        var pins = await ResolveAgentPinsAsync(db, graph, tenantId).ConfigureAwait(false);

        var issues = PromotionGraphValidator.Validate(graph, allowed.Select(s => (s.TargetType, s.ScopeName)).ToList(), pins);
        var scopes = CredentialScopeDeriver.Derive(graph, pins)
            .OrderBy(s => s.TargetType, StringComparer.Ordinal)
            .ThenBy(s => s.ScopeName, StringComparer.Ordinal)
            .Select(s => new CredentialScopeUse(s.TargetType, s.ScopeName))
            .ToList();

        return new PromotionCheck(issues, scopes);
    }

    /// <summary>One row of the agent version query.</summary>
    private sealed class VersionRow
    {
        /// <summary>The agent version id.</summary>
        public Guid AgentVersionId { get; set; }

        /// <summary>The agent id.</summary>
        public Guid AgentId { get; set; }

        /// <summary>Draft or Published.</summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>Whether the agent is archived.</summary>
        public bool IsArchived { get; set; }
    }

    /// <summary>One row of the pinned tool version query.</summary>
    private sealed class ToolRow
    {
        /// <summary>The agent version that pins the tool version.</summary>
        public Guid AgentVersionId { get; set; }

        /// <summary>The tool version id.</summary>
        public Guid ToolVersionId { get; set; }

        /// <summary>Draft or Published.</summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>The captured tool name (null while a draft).</summary>
        public string? ToolName { get; set; }

        /// <summary>The credential target type, if any.</summary>
        public string? CredentialTargetType { get; set; }

        /// <summary>The credential scope name, if any.</summary>
        public string? CredentialScopeName { get; set; }
    }

    /// <summary>
    /// Reads the agent versions (and their tool versions) pinned by the graph's agent.invoke nodes, for one tenant.
    /// </summary>
    /// <param name="db">The Registry database context.</param>
    /// <param name="graph">The graph whose nodes are inspected.</param>
    /// <param name="tenantId">The tenant that must own both the agent and every pinned tool.</param>
    /// <returns>The pins found, keyed by agent version id; null when the graph has no agent.invoke node. A version of another tenant is simply absent.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Collect the literal GUIDs from the nodes' AgentVersionId properties (anything else is the validator's to refuse).
    /// 2. Query agent versions joined to agents, filtered by tenant, with parameters only.
    /// 3. Query the tool versions those versions pin, joined to tools filtered by the same tenant, so a foreign tool never resolves.
    /// 4. Assemble the pins.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, ResolvedAgentPin>?> ResolveAgentPinsAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph, Guid tenantId)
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

        var result = new Dictionary<Guid, ResolvedAgentPin>();
        if (ids.Count == 0)
        {
            return result;
        }

        var names = string.Join(",", ids.Select((_, i) => "@v" + i));
        SqlParameter[] Parameters() => ids.Select((id, i) => new SqlParameter("@v" + i, SqlDbType.UniqueIdentifier) { Value = id })
            .Append(new SqlParameter("@t", SqlDbType.UniqueIdentifier) { Value = tenantId })
            .ToArray();

        var versions = await db.Database.SqlQueryRaw<VersionRow>(
            "SELECT av.AgentVersionId, av.AgentId, av.Status, CAST(CASE WHEN a.ArchivedAt IS NULL THEN 0 ELSE 1 END AS bit) AS IsArchived "
            + "FROM agents.AgentVersions av INNER JOIN agents.Agents a ON a.AgentId = av.AgentId "
            + $"WHERE a.TenantId = @t AND av.AgentVersionId IN ({names})",
            Parameters()).ToListAsync().ConfigureAwait(false);

        var tools = versions.Count == 0
            ? new List<ToolRow>()
            : await db.Database.SqlQueryRaw<ToolRow>(
                "SELECT avt.AgentVersionId, tv.ToolVersionId, tv.Status, tv.CapturedToolName AS ToolName, tv.CredentialTargetType, tv.CredentialScopeName "
                + "FROM agents.AgentVersionTools avt "
                + "INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId "
                + "INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId AND t.TenantId = @t "
                + $"WHERE avt.AgentVersionId IN ({names})",
                Parameters()).ToListAsync().ConfigureAwait(false);

        foreach (var version in versions)
        {
            var pinned = tools.Where(t => t.AgentVersionId == version.AgentVersionId)
                .Select(t => new ResolvedToolPin(
                    t.ToolVersionId,
                    t.ToolName ?? t.ToolVersionId.ToString(),
                    t.Status == "Published",
                    t.CredentialTargetType,
                    t.CredentialScopeName))
                .ToList();
            result[version.AgentVersionId] = new ResolvedAgentPin(
                version.AgentVersionId, version.AgentId, version.Status == "Published", version.IsArchived, pinned);
        }

        return result;
    }
}
