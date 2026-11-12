// File: PinnedAgentLoader.cs
// Loads exactly the pinned agent version (and its pinned tool versions) for one agent.invoke execution,
// through the Agent Catalog's read contracts only. It runs inside the node executor, which runs as a DTF
// activity, never in the orchestrator body, so the orchestration stays deterministic and nothing is read
// from the catalog during replay. The tenant is the run's, never the node's. It never resolves "latest":
// the only input is the AgentVersionId the node pins.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Loads and validates a pinned agent version at run time.</summary>
public sealed class PinnedAgentLoader
{
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>Creates the loader. The catalog readers are scoped, so each load opens its own scope.</summary>
    /// <param name="scopeFactory">Creates the per-load scope.</param>
    public PinnedAgentLoader(IServiceScopeFactory scopeFactory) => _scopeFactory = scopeFactory;

    /// <summary>
    /// Loads the pinned version.
    /// </summary>
    /// <param name="tenantId">The run's tenant (from the run context).</param>
    /// <param name="agentId">The AgentId the node names; must be the pinned version's agent.</param>
    /// <param name="agentVersionId">The exact pinned agent version.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The agent, or a failure that names why it cannot run.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read that exact version for this tenant; a missing or other-tenant version is the same answer (absent).
    /// 2. Refuse a Draft version, an archived agent, and a version that belongs to a different agent than the node names.
    /// 3. Read the exact pinned tool versions for this tenant; refuse if any is missing or not Published.
    /// 4. Refuse two pinned tools that share a name (the model could not tell them apart).
    /// </remarks>
    public async Task<PinnedAgentLoadResult> LoadAsync(Guid tenantId, Guid agentId, Guid agentVersionId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var agents = scope.ServiceProvider.GetRequiredService<IAgentCatalogReader>();
        var tools = scope.ServiceProvider.GetRequiredService<IToolCatalogReader>();

        var version = await agents.GetVersionAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return PinnedAgentLoadResult.Fail("The pinned agent version does not exist for this tenant.");
        }

        if (version.Status != DefinitionStatus.Published)
        {
            return PinnedAgentLoadResult.Fail("The pinned agent version is not published; only a published version can run.");
        }

        if (version.IsArchived)
        {
            return PinnedAgentLoadResult.Fail("The pinned agent version belongs to an archived agent.");
        }

        if (version.AgentId != agentId)
        {
            return PinnedAgentLoadResult.Fail("The node's AgentId does not match the agent the pinned version belongs to.");
        }

        var definitions = await tools.GetVersionsAsync(tenantId, version.ToolVersionIds, cancellationToken).ConfigureAwait(false);
        if (definitions.Count != version.ToolVersionIds.Distinct().Count())
        {
            return PinnedAgentLoadResult.Fail("A tool version pinned by the agent version does not exist for this tenant.");
        }

        var unpublished = definitions.FirstOrDefault(d => d.Status != DefinitionStatus.Published);
        if (unpublished is not null)
        {
            return PinnedAgentLoadResult.Fail("A tool version pinned by the agent version is not published.");
        }

        var duplicate = definitions.GroupBy(d => d.ToolName, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            return PinnedAgentLoadResult.Fail($"The agent version pins two tools named '{duplicate.Key}'.");
        }

        return PinnedAgentLoadResult.Ok(new PinnedAgent(version, definitions.Select(d => new PinnedTool(d)).ToList()));
    }
}
