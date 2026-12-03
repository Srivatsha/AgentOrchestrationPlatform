// File: EfAgentUsageReader.cs
// Implements the Agent Catalog's IAgentUsageReader (the Agent Hub "where used" for an agent) over the Workflow
// Registry's own tables, so the catalog never reads registry data itself. Tenant isolation comes from the
// registry context's tenant-filtered, not-deleted definitions plus an explicit tenant comparison; soft-deleted
// workflows are never read.
//
// Finding pins. The registry does NOT canonicalise an agent.invoke node's AgentVersionId: it stores the string the
// client sent, and both promotion and the Runner accept anything Guid.TryParse accepts (upper case, braces, the
// 32-digit "N" form, the "X" form). So the candidate search is a LIKE on the first 8 hex digits of the id, which
// appear contiguously in every one of those forms (the column's collation is case-insensitive), and every candidate
// is then CONFIRMED by parsing the graph: only an agent.invoke node (node type compared ordinally, like the registry)
// whose "AgentVersionId" property (key compared ordinally, like the registry's dictionary) parses to the id counts.
// A GUID that merely appears in a description or another property is not a hit.
//
// Caps (security review, build-library-console). The project filter is applied in the query and the result cap is
// applied AFTER confirmation, so hidden or decoy candidates cannot use up the cap and make a used agent look unused.
// Candidates are read in pages up to a scan bound; reaching the result cap or the scan bound sets Truncated.
// A graph that does not parse (or holds hostile content such as deep nesting or invalid escapes) is omitted, never
// an exception.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>Finds the workflow versions that pin given agent versions.</summary>
public sealed class EfAgentUsageReader : IAgentUsageReader
{
    /// <summary>The node type whose AgentVersionId property is a pin (compared ordinally, as the registry and Runner do).</summary>
    private const string AgentInvokeNodeType = "agent.invoke";

    /// <summary>build-router-step (17.1a): a Router pins an agent version too, so it counts as a use of that version (archive and usage views).</summary>
    private const string RouterNodeType = "agent.router";

    /// <summary>The node property holding the pin (compared ordinally, as the registry's property dictionary does).</summary>
    private const string AgentVersionIdProperty = "AgentVersionId";

    /// <summary>The most confirmed rows returned in total; more sets Truncated.</summary>
    public const int MaxResults = 500;

    /// <summary>Candidate rows read per page.</summary>
    private const int PageSize = 200;

    /// <summary>The most candidate rows examined per agent version, so decoy mentions cannot make the read unbounded; reaching it sets Truncated.</summary>
    public const int MaxCandidatesScannedPerAgentVersion = 5000;

    private readonly WorkflowRegistryDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The tenant-scoped registry context.</param>
    public EfAgentUsageReader(WorkflowRegistryDbContext db) => _db = db;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For each distinct agent version id, page through the tenant's not-deleted workflows' versions, in projects the caller may
    ///    see (or with no project), whose graph text contains the id's first 8 hex digits, in a stable order.
    /// 2. Confirm each candidate by parsing its graph (<see cref="GraphPins"/>); keep only real pins.
    /// 3. Stop at MaxResults confirmed rows (one more found sets Truncated) or at the scan bound for that id (sets Truncated when
    ///    more candidates remain).
    /// </remarks>
    public async Task<WorkflowPinUsageResult> FindWorkflowVersionsPinningAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, IReadOnlyCollection<Guid>? visibleProjectIds, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var visible = visibleProjectIds?.ToList();
        var definitions = _db.ActiveWorkflowDefinitions.Where(d => d.TenantId == tenant);
        if (visible is not null)
        {
            definitions = definitions.Where(d => d.ProjectId == null || visible.Contains(d.ProjectId.Value));
        }

        var result = new List<WorkflowPinUsage>();
        var truncated = false;
        foreach (var agentVersionId in agentVersionIds.Distinct())
        {
            var pattern = "%" + agentVersionId.ToString("N")[..8] + "%";
            var query = _db.WorkflowVersions.AsNoTracking()
                .Where(v => EF.Functions.Like(v.GraphDocument, pattern))
                .Join(definitions, v => v.WorkflowId, d => d.WorkflowId,
                    (v, d) => new { v.WorkflowVersionId, v.VersionNumber, v.Status, v.GraphDocument, d.WorkflowId, d.Name, d.ProjectId })
                .OrderBy(x => x.Name).ThenBy(x => x.WorkflowId).ThenByDescending(x => x.VersionNumber).ThenBy(x => x.WorkflowVersionId);

            var scanned = 0;
            while (true)
            {
                var take = Math.Min(PageSize, MaxCandidatesScannedPerAgentVersion - scanned);
                if (take <= 0)
                {
                    // Scan bound reached: Truncated only when at least one more candidate exists.
                    truncated |= await query.Skip(scanned).AnyAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                var page = await query.Skip(scanned).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
                scanned += page.Count;
                foreach (var c in page.Where(c => GraphPins(c.GraphDocument, agentVersionId)))
                {
                    if (result.Count >= MaxResults)
                    {
                        return new WorkflowPinUsageResult(result, true);
                    }

                    result.Add(new WorkflowPinUsage(c.WorkflowId, c.Name, c.ProjectId, c.WorkflowVersionId, c.VersionNumber, c.Status, agentVersionId));
                }

                if (page.Count < take)
                {
                    break;
                }
            }
        }

        return new WorkflowPinUsageResult(result, truncated);
    }

    /// <summary>Whether the graph JSON has an agent.invoke node whose AgentVersionId property parses to the id.</summary>
    /// <param name="graphJson">The stored graph document.</param>
    /// <param name="agentVersionId">The agent version looked for.</param>
    /// <returns>True when pinned; false for a graph that does not parse, holds hostile content, or does not pin it. Never throws for bad content.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse with the default limits (max depth 64); a graph that does not parse is not a hit.
    /// 2. Walk the nodes array. Structural names (Nodes, NodeType, Properties) are matched case-insensitively, as the registry's mapper
    ///    reads them; the node type VALUE and the AgentVersionId property KEY are compared ordinally, as the registry and Runner do,
    ///    so a look-alike key ("agentVersionId") neither counts nor hides the real one.
    /// 3. A node counts when its type is agent.invoke and its AgentVersionId parses (Guid.TryParse, like the Runner) to the id.
    /// 4. JsonException (malformed or too deep), ArgumentException (text that cannot be transcoded) and InvalidOperationException
    ///    (an invalid escaped surrogate met while reading a name or string) all mean "not a hit".
    /// </remarks>
    public static bool GraphPins(string graphJson, Guid agentVersionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(graphJson);
            if (!TryGetIgnoreCase(doc.RootElement, "nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var node in nodes.EnumerateArray())
            {
                if (TryGetIgnoreCase(node, "nodeType", out var type) && type.ValueKind == JsonValueKind.String
                    && (string.Equals(type.GetString(), AgentInvokeNodeType, StringComparison.Ordinal) || string.Equals(type.GetString(), RouterNodeType, StringComparison.Ordinal))
                    && TryGetIgnoreCase(node, "properties", out var props) && props.ValueKind == JsonValueKind.Object
                    && props.TryGetProperty(AgentVersionIdProperty, out var pinned) && pinned.ValueKind == JsonValueKind.String
                    && Guid.TryParse(pinned.GetString(), out var id) && id == agentVersionId)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Reads a structural property by name, ignoring case (the registry mapper deserializes structural names case-insensitively).</summary>
    /// <param name="element">The object to read.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value when found.</param>
    /// <returns>True when the element is an object that has the property.</returns>
    private static bool TryGetIgnoreCase(JsonElement element, string name, out JsonElement value)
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
