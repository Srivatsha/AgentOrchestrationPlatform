// File: EfAgentUsageReader.cs
// Implements the Agent Catalog's IAgentUsageReader (the Agent Hub "where used" for an agent) over the Workflow
// Registry's own tables, so the catalog never reads registry data itself. Tenant isolation comes from the
// registry context's tenant-filtered, not-deleted definitions plus an explicit tenant comparison. A candidate
// version is found by a LIKE on the stored graph JSON for the agent version id, then CONFIRMED by parsing the
// graph: only an agent.invoke node whose AgentVersionId property equals the id counts, so a GUID that merely
// appears in a description or another property is not a hit. The result is not filtered by project access;
// the controller does that with IProjectAccessPolicy.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>Finds the workflow versions that pin given agent versions.</summary>
public sealed class EfAgentUsageReader : IAgentUsageReader
{
    /// <summary>The node type whose AgentVersionId property is a pin.</summary>
    private const string AgentInvokeNodeType = "agent.invoke";

    /// <summary>The most candidate rows read per agent version, so one popular agent cannot make the read unbounded.</summary>
    private const int MaxCandidatesPerAgentVersion = 500;

    private readonly WorkflowRegistryDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The tenant-scoped registry context.</param>
    public EfAgentUsageReader(WorkflowRegistryDbContext db) => _db = db;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For each distinct agent version id, select the tenant's not-deleted workflows' versions whose graph text contains the id.
    /// 2. Parse each candidate's graph and keep it only when an agent.invoke node pins exactly that id.
    /// 3. Return one row per (workflow version, agent version), newest workflow versions first within a workflow.
    /// </remarks>
    public async Task<IReadOnlyList<WorkflowPinUsage>> FindWorkflowVersionsPinningAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var result = new List<WorkflowPinUsage>();
        foreach (var agentVersionId in agentVersionIds.Distinct())
        {
            var pattern = "%" + agentVersionId.ToString("D") + "%";
            var candidates = await _db.WorkflowVersions.AsNoTracking()
                .Where(v => EF.Functions.Like(v.GraphDocument, pattern))
                .Join(_db.ActiveWorkflowDefinitions.Where(d => d.TenantId == tenant), v => v.WorkflowId, d => d.WorkflowId,
                    (v, d) => new { v.WorkflowVersionId, v.VersionNumber, v.Status, v.GraphDocument, d.WorkflowId, d.Name, d.ProjectId })
                .OrderBy(x => x.Name).ThenByDescending(x => x.VersionNumber)
                .Take(MaxCandidatesPerAgentVersion)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            foreach (var c in candidates.Where(c => GraphPins(c.GraphDocument, agentVersionId)))
            {
                result.Add(new WorkflowPinUsage(c.WorkflowId, c.Name, c.ProjectId, c.WorkflowVersionId, c.VersionNumber, c.Status, agentVersionId));
            }
        }

        return result;
    }

    /// <summary>Whether the graph JSON has an agent.invoke node whose AgentVersionId property equals the id.</summary>
    /// <param name="graphJson">The stored graph document.</param>
    /// <param name="agentVersionId">The agent version looked for.</param>
    /// <returns>True when pinned; false for a graph that does not parse or does not pin it.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse leniently; a graph that does not parse is not a hit (no exception reaches the caller).
    /// 2. Walk the nodes array; property names are matched case-insensitively, as the registry's own mapper reads them.
    /// 3. A node counts when its type is agent.invoke and its AgentVersionId parses to the id.
    /// </remarks>
    public static bool GraphPins(string graphJson, Guid agentVersionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(graphJson);
            if (!TryGet(doc.RootElement, "nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var node in nodes.EnumerateArray())
            {
                if (TryGet(node, "nodeType", out var type) && type.ValueKind == JsonValueKind.String
                    && string.Equals(type.GetString(), AgentInvokeNodeType, StringComparison.OrdinalIgnoreCase)
                    && TryGet(node, "properties", out var props)
                    && TryGet(props, "AgentVersionId", out var pinned) && pinned.ValueKind == JsonValueKind.String
                    && Guid.TryParse(pinned.GetString(), out var id) && id == agentVersionId)
                {
                    return true;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads a property by name, ignoring case.</summary>
    /// <param name="element">The object to read.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value when found.</param>
    /// <returns>True when the element is an object that has the property.</returns>
    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in element.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
