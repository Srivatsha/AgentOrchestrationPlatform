// File: PinnedAgentLoader.cs
// Loads exactly the pinned agent version (and its pinned tool versions) for one agent.invoke execution,
// through the Agent Catalog's read contracts only. It runs inside the node executor, which runs as a DTF
// activity, never in the orchestrator body, so the orchestration stays deterministic and nothing is read
// from the catalog during replay. The tenant is the run's, never the node's. It never resolves "latest":
// the only input is the AgentVersionId the node pins.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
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
    /// 4. Refuse a pinned tool whose owning tool has been archived (clear reason, before any model call), a pinned tool whose name
    ///    does not match the provider-safe pattern (letters, digits, underscore, hyphen, 1 to 64), and two pinned tools that share a name
    ///    (the model could not tell them apart).
    /// 5. Read the tenant's current tool-call maximum and delegation depth setting for the run's tenant; the caller enforces the lower of the maximum and the version's caps.
    /// 6. (build-agents-as-tools) Build the Agent Card of every delegate version the version pins; a pin with no card fails the load.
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

        var archived = definitions.FirstOrDefault(d => d.IsArchived);
        if (archived is not null)
        {
            return PinnedAgentLoadResult.Fail("A tool pinned by the agent version has been archived, so this agent version can no longer run.");
        }

        var badName = definitions.FirstOrDefault(d => !ToolNameRule.IsProviderSafe(d.ToolName));
        if (badName is not null)
        {
            return PinnedAgentLoadResult.Fail($"A tool pinned by the agent version has a name that does not match {ToolNameRule.Pattern}, so no model provider would accept it.");
        }

        if (definitions.Any(d => string.Equals(d.ToolName, ToolNameRule.ReservedArtifactToolName, StringComparison.OrdinalIgnoreCase)))
        {
            return PinnedAgentLoadResult.Fail($"A tool pinned by the agent version is named '{ToolNameRule.ReservedArtifactToolName}', a name reserved for a built-in tool (C46).");
        }

        var duplicate = definitions.GroupBy(d => d.ToolName, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            return PinnedAgentLoadResult.Fail($"The agent version pins two tools named '{duplicate.Key}'.");
        }

        var settings = scope.ServiceProvider.GetRequiredService<ITenantAgentSettingsService>();
        var tenantSettings = await settings.GetAsync(tenantId, cancellationToken).ConfigureAwait(false);
        // build-agents-as-tools: the delegate agents this version pins, as Agent Cards built from the exact published versions of this tenant. A pin that no longer yields a card (archived, no schema, other tenant)
        // makes the version unable to run, like an archived tool, so the step fails before any model call.
        IReadOnlyList<AgentCard>? cards = null;
        if (version.DelegateVersionIds is { Count: > 0 } delegateIds)
        {
            var delegateCatalog = scope.ServiceProvider.GetService<IAgentDelegateCatalog>();
            if (delegateCatalog is null)
            {
                return PinnedAgentLoadResult.Fail("This agent version calls other agents, which this runner cannot do.");
            }

            cards = await delegateCatalog.GetCardsAsync(tenantId, delegateIds, cancellationToken).ConfigureAwait(false);
            if (cards.Count != delegateIds.Distinct().Count())
            {
                return PinnedAgentLoadResult.Fail("An agent pinned as a delegate by the agent version can no longer be called (it is archived, not published, has no contract, or does not exist for this tenant).");
            }
        }

        return PinnedAgentLoadResult.Ok(new PinnedAgent(
            version, definitions.Select(d => new PinnedTool(d)).ToList(), tenantSettings.ToLimits(), tenantSettings.ToolResultWindow, cards, tenantSettings.MaxDelegationDepth));
    }
}
