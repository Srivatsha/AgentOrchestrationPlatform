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

    /// <summary>Creates the resolver.</summary>
    /// <param name="agents">The Agent Catalog's agent-version read contract.</param>
    /// <param name="tools">The Agent Catalog's tool-version read contract.</param>
    public AgentPinResolver(IAgentCatalogReader agents, IToolCatalogReader tools)
    {
        _agents = agents;
        _tools = tools;
    }

    /// <summary>
    /// Builds a resolver over the Catalog's SQL stores for a connection string (used by tests and simple compositions).
    /// </summary>
    /// <param name="connectionString">The connection string of the database that holds the Catalog.</param>
    /// <returns>A resolver backed by the real Catalog readers.</returns>
    public static AgentPinResolver ForConnectionString(string connectionString) => new(
        new AgentCatalogReader(new SqlAgentCatalogStore(connectionString)),
        new ToolCatalogReader(new SqlToolCatalogStore(connectionString)));

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For each distinct agent version id, read it for the tenant through IAgentCatalogReader.GetVersionAsync; one the tenant cannot see is skipped (absent).
    /// 2. Read the tool versions it pins through IToolCatalogReader.GetVersionsAsync for the same tenant, in batches within the reader's limit; a tool version of another tenant never comes back.
    /// 3. Map to ResolvedAgentPin, also carrying how many tool versions the agent version pins, so a pinned tool that did not resolve can be detected.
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

            var pinned = resolved
                .Select(t => new ResolvedToolPin(
                    t.ToolVersionId,
                    string.IsNullOrEmpty(t.ToolName) ? t.ToolVersionId.ToString() : t.ToolName,
                    t.Status == DefinitionStatus.Published,
                    t.CredentialTargetType,
                    t.CredentialScopeName,
                    t.IsArchived,
                    t.AvailabilityRefusalCode is not null,
                    t.EffectiveOperationKey,
                    t.AvailabilityRefusalCode))
                .ToList();

            result[version.AgentVersionId] = new ResolvedAgentPin(
                version.AgentVersionId,
                version.AgentId,
                version.Status == DefinitionStatus.Published,
                version.IsArchived,
                pinned,
                toolVersionIds.Count);
        }

        return result;
    }
}
