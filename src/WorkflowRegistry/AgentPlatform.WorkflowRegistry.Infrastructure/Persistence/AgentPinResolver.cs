// File: AgentPinResolver.cs
// Implements the Registry's IAgentPinResolver port over the Agent Catalog's read contracts
// (IAgentCatalogReader.GetVersionAsync and IToolCatalogReader.GetVersionsAsync), with the tenant passed
// explicitly on every call. The Registry therefore never reads the Catalog's tables itself.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>Resolves agent pins through the Agent Catalog's read contracts.</summary>
public sealed class AgentPinResolver : IAgentPinResolver
{
    private readonly IAgentCatalogReader _agents;
    private readonly IToolCatalogReader _tools;
    private readonly IConnectorAvailabilityReader _connectors;

    /// <summary>Creates the resolver.</summary>
    /// <param name="agents">The Agent Catalog's agent-version read contract.</param>
    /// <param name="tools">The Agent Catalog's tool-version read contract.</param>
    /// <param name="connectors">The Agent Catalog's read-only connector operation availability contract.</param>
    public AgentPinResolver(IAgentCatalogReader agents, IToolCatalogReader tools, IConnectorAvailabilityReader connectors)
    {
        _agents = agents;
        _tools = tools;
        _connectors = connectors;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For each toolkit.http node, read its ConnectorType (default HttpApi) and optional ConnectorOperationKey.
    /// 2. Ask the availability reader (cached per distinct connector/operation pair within the call) and map to ToolkitNodeAvailability.
    /// 3. A read failure propagates: promotion fails closed rather than waving a node through.
    /// </remarks>
    public async Task<IReadOnlyDictionary<string, ToolkitNodeAvailability>> ResolveToolkitNodesAsync(Domain.Entities.WorkflowGraphDocument graph, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ToolkitNodeAvailability>(StringComparer.Ordinal);
        var cache = new Dictionary<(string, string?), ConnectorAvailability>();
        foreach (var node in graph.Nodes.Where(n => n.NodeType == "toolkit.http"))
        {
            var connectorType = node.Properties.TryGetValue("ConnectorType", out var c) && !string.IsNullOrWhiteSpace(c) ? c : ConnectorOperationRule.HttpApiConnectorType;
            var key = node.Properties.TryGetValue("ConnectorOperationKey", out var k) && !string.IsNullOrWhiteSpace(k) ? k : null;
            if (!cache.TryGetValue((connectorType, key), out var availability))
            {
                availability = await _connectors.GetAsync(connectorType, key, cancellationToken).ConfigureAwait(false);
                cache[(connectorType, key)] = availability;
            }

            var isRequest = ConnectorOperationRule.IsLegacyRequest(connectorType, availability.EffectiveOperationKey);
            result[node.NodeId] = new ToolkitNodeAvailability(node.NodeId, connectorType, availability.EffectiveOperationKey, availability.RefusalCode, isRequest);
        }

        return result;
    }

    /// <summary>
    /// Builds a resolver over the Catalog's SQL stores for a connection string (used by tests and simple compositions).
    /// </summary>
    /// <param name="connectionString">The connection string of the database that holds the Catalog.</param>
    /// <returns>A resolver backed by the real Catalog readers.</returns>
    public static AgentPinResolver ForConnectionString(string connectionString) => new(
        new AgentCatalogReader(new SqlAgentCatalogStore(connectionString)),
        new ToolCatalogReader(new SqlToolCatalogStore(connectionString)),
        new SqlConnectorAvailabilityReader(connectionString));

    /// <summary>Maps a catalog tool version onto the facts promotion needs about it.</summary>
    /// <param name="t">The tool version as the catalog reader returns it.</param>
    /// <returns>The resolved pin (including project, tool id and whether the operation has a runtime).</returns>
    private static ResolvedToolPin MapTool(ToolVersionDefinition t) => new(
        t.ToolVersionId,
        string.IsNullOrEmpty(t.ToolName) ? t.ToolVersionId.ToString() : t.ToolName,
        t.Status == DefinitionStatus.Published,
        t.CredentialTargetType,
        t.CredentialScopeName,
        t.IsArchived,
        t.AvailabilityRefusalCode is not null,
        t.EffectiveOperationKey,
        t.AvailabilityRefusalCode,
        t.DefinitionRefusalCode,
        t.ProjectId,
        t.ToolId,
        ConnectorOperationRule.HasRuntime(t.ConnectorType, t.EffectiveOperationKey));

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the tool versions for the tenant through IToolCatalogReader.GetVersionsAsync, in batches within the reader's limit; a version of another tenant never comes back.
    /// 2. Map each to a ResolvedToolPin (the same mapping an agent's pinned tools use).
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, ResolvedToolPin>> ResolveToolVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ResolvedToolPin>();
        foreach (var batch in toolVersionIds.Distinct().Chunk(ToolCatalogReader.MaxVersionIdsPerLookup))
        {
            foreach (var tool in await _tools.GetVersionsAsync(tenantId, batch, cancellationToken).ConfigureAwait(false))
            {
                result[tool.ToolVersionId] = MapTool(tool);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For each distinct agent version id, read it for the tenant through IAgentCatalogReader.GetVersionAsync; one the tenant cannot see is skipped (absent).
    /// 2. Read the tool versions it pins through IToolCatalogReader.GetVersionsAsync for the same tenant, in batches within the reader's limit; a tool version of another tenant never comes back.
    /// 3. Map to ResolvedAgentPin, also carrying how many tool versions the agent version pins, so a pinned tool that did not resolve can be detected, the version's contract schemas (null when schema-less),
    ///    its delegate version ids and its declared capabilities' connection ids (so the scope collector can follow the pinned graph).
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, ResolvedAgentPin>> ResolveAsync(Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ResolvedAgentPin>();
        foreach (var agentVersionId in agentVersionIds.Distinct())
        {
            var version = await _agents.GetVersionAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                continue;
            }

            var toolVersionIds = version.ToolVersionIds.Distinct().ToList();
            var resolved = new List<ToolVersionDefinition>();
            foreach (var batch in toolVersionIds.Chunk(ToolCatalogReader.MaxVersionIdsPerLookup))
            {
                resolved.AddRange(await _tools.GetVersionsAsync(tenantId, batch, cancellationToken).ConfigureAwait(false));
            }

            var pinned = resolved.Select(MapTool).ToList();

            result[version.AgentVersionId] = new ResolvedAgentPin(
                version.AgentVersionId,
                version.AgentId,
                version.Status == DefinitionStatus.Published,
                version.IsArchived,
                pinned,
                toolVersionIds.Count,
                version.InputSchemaJson,
                version.OutputSchemaJson,
                (version.DelegateVersionIds ?? Array.Empty<Guid>()).Distinct().ToList(),
                (version.Capabilities ?? Array.Empty<CapabilityDeclaration>()).Where(c => c.ConnectionId is { } cid && cid != Guid.Empty).Select(c => c.ConnectionId!.Value).Distinct().ToList());
        }

        return result;
    }
}
