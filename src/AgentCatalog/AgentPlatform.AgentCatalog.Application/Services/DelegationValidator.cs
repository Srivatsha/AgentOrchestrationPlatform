// File: DelegationValidator.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 section 5 and amendment A2). Judges the delegate pins of an agent version, on draft save (and add), in the picker, and again at publish,
// with stable refusal codes (see DelegationCodes). It reads facts through IDelegationGraphReader (tenant-filtered in SQL) and the capability list through ICapabilityCatalogReader (data in
// ref.CapabilityOperations: which operations write is data, never a code list), and the tenant's depth limit through ITenantAgentSettingsService. Pure decisions live in the Domain
// (DelegationGraph); this class only gathers the facts and maps findings to messages.
// Per pin, in this order: found in the caller's tenant (a foreign version is "not found"), not the caller's own agent, Published and not archived, tenant-wide or in the caller agent's project
// (the same reach rule tool pins use), both schemas present, and read-only (the callee and everything it can reach through its own delegates: no write tool, no write capability, nothing that can
// ask a person). Then, for the whole pin set: no cycle, and not deeper than the tenant's limit. The SQL triggers repeat the tenant and published rules for any writer that bypasses this class.
// Nothing here logs a prompt, a schema or a secret.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>The outcome for one pinned or candidate version.</summary>
/// <param name="VersionId">The version asked about.</param>
/// <param name="Node">The loaded node, or null when it was not found in the tenant.</param>
/// <param name="Refusal">Why it cannot be pinned, or null when it can.</param>
public sealed record DelegateEvaluation(Guid VersionId, DelegationNode? Node, DelegateRefusal? Refusal);

/// <summary>Judges delegate pins.</summary>
public interface IDelegationValidator
{
    /// <summary>Judges each version as a callee of an agent (found, not self, published, reachable, schemas, read-only); does not throw for a refusal.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="callerAgentId">The agent that would call them, or null when unknown.</param>
    /// <param name="callerProjectId">That agent's project, or null for a tenant-wide agent.</param>
    /// <param name="versionIds">The versions to judge (duplicates are judged once).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>One evaluation per distinct version, in order.</returns>
    Task<IReadOnlyList<DelegateEvaluation>> EvaluateAsync(
        Guid tenantId, Guid? callerAgentId, Guid? callerProjectId, IReadOnlyList<Guid> versionIds, CancellationToken cancellationToken);

    /// <summary>Checks a draft's pin set at save (or add): every pin, then no cycle, then depth.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="agentId">The agent whose draft is saved.</param>
    /// <param name="agentProjectId">That agent's project, or null.</param>
    /// <param name="pinVersionIds">The pins the draft would hold.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="AgentCatalogValidationException">A rule is broken; the code is the first problem's.</exception>
    Task ValidatePinsAsync(Guid tenantId, Guid agentId, Guid? agentProjectId, IReadOnlyList<Guid> pinVersionIds, CancellationToken cancellationToken);

    /// <summary>Checks a version's pins again at publish (the callee graph and the tenant's limit may have changed since the draft was saved).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="version">The draft being published.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="AgentCatalogValidationException">A rule is broken; the code is the first problem's.</exception>
    Task ValidateForPublishAsync(Guid tenantId, AgentVersionDefinition version, CancellationToken cancellationToken);
}

/// <summary>The default validator.</summary>
public sealed class DelegationValidator : IDelegationValidator
{
    /// <summary>The most versions a pin-graph check loads before it refuses with DELEGATION_GRAPH_TOO_LARGE.</summary>
    public const int MaxGraphNodes = 1000;

    private readonly IDelegationGraphReader _graph;
    private readonly ICapabilityCatalogReader _capabilities;
    private readonly ITenantAgentSettingsService _settings;
    private readonly ILogger<DelegationValidator> _logger;

    /// <summary>Creates the validator.</summary>
    /// <param name="graph">Loads versions and the pin graph (tenant-filtered).</param>
    /// <param name="capabilities">The capability list (which operations write).</param>
    /// <param name="settings">The tenant's depth limit.</param>
    /// <param name="logger">Records refusals (codes and counts only).</param>
    public DelegationValidator(IDelegationGraphReader graph, ICapabilityCatalogReader capabilities, ITenantAgentSettingsService settings, ILogger<DelegationValidator> logger)
    {
        _graph = graph;
        _capabilities = capabilities;
        _settings = settings;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the named versions in the tenant (a missing or foreign one is DELEGATE_NOT_FOUND).
    /// 2. Judge the cheap facts per version in a fixed order: own agent, published and not archived, project reach, both schemas.
    /// 3. Load the closure below the survivors (bounded) and walk each survivor's graph with the read-only rule over the capability list.
    /// </remarks>
    public async Task<IReadOnlyList<DelegateEvaluation>> EvaluateAsync(
        Guid tenantId, Guid? callerAgentId, Guid? callerProjectId, IReadOnlyList<Guid> versionIds, CancellationToken cancellationToken)
    {
        var ids = versionIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return Array.Empty<DelegateEvaluation>();
        }

        var loaded = (await _graph.LoadNodesAsync(tenantId, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(n => n.VersionId);
        var refusals = new Dictionary<Guid, DelegateRefusal>();
        var survivors = new List<Guid>();
        foreach (var id in ids)
        {
            var refusal = !loaded.TryGetValue(id, out var node) ? NotFound() : CheapRefusal(node, callerAgentId, callerProjectId);
            if (refusal is null)
            {
                survivors.Add(id);
            }
            else
            {
                refusals[id] = refusal;
            }
        }

        if (survivors.Count > 0)
        {
            var closure = await _graph.LoadClosureAsync(tenantId, survivors, MaxGraphNodes, cancellationToken).ConfigureAwait(false);
            var snapshot = await BuildSnapshotAsync(closure, cancellationToken).ConfigureAwait(false);
            foreach (var id in survivors)
            {
                if (DelegationGraph.FindNotReadOnly(snapshot, id) is { } finding)
                {
                    refusals[id] = NotReadOnly(finding);
                }
            }
        }

        return ids.Select(id => new DelegateEvaluation(id, loaded.GetValueOrDefault(id), refusals.GetValueOrDefault(id))).ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Judge every pin (see EvaluateAsync) and throw the problems together, coded by path delegates[i].
    /// 2. Check the whole pin graph for a cycle and for the tenant's depth limit.
    /// </remarks>
    public async Task ValidatePinsAsync(Guid tenantId, Guid agentId, Guid? agentProjectId, IReadOnlyList<Guid> pinVersionIds, CancellationToken cancellationToken)
    {
        var pins = pinVersionIds.Distinct().ToArray();
        if (pins.Length == 0)
        {
            return;
        }

        var evaluations = await EvaluateAsync(tenantId, agentId, agentProjectId, pins, cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(evaluations, pins);
        await CheckGraphAsync(tenantId, Guid.NewGuid(), pins, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. A version with no pins needs nothing.
    /// 2. Otherwise judge every pin as at save (the callee could not change, being published, but its agent may have been archived and its own graph may have grown), then the graph rules with the version itself as the root.
    /// </remarks>
    public async Task ValidateForPublishAsync(Guid tenantId, AgentVersionDefinition version, CancellationToken cancellationToken)
    {
        var pins = (version.DelegateVersionIds ?? Array.Empty<Guid>()).Distinct().ToArray();
        if (pins.Length == 0)
        {
            return;
        }

        var evaluations = await EvaluateAsync(tenantId, version.AgentId, version.ProjectId, pins, cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(evaluations, pins);
        await CheckGraphAsync(tenantId, version.AgentVersionId, pins, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Throws one validation exception listing every refused pin.</summary>
    /// <param name="evaluations">The evaluations.</param>
    /// <param name="pins">The pins in request order (for the paths).</param>
    /// <exception cref="AgentCatalogValidationException">At least one pin was refused.</exception>
    private void ThrowIfRefused(IReadOnlyList<DelegateEvaluation> evaluations, IReadOnlyList<Guid> pins)
    {
        var problems = new List<ValidationDetail>();
        foreach (var evaluation in evaluations.Where(e => e.Refusal is not null))
        {
            problems.Add(new ValidationDetail(evaluation.Refusal!.Code, $"delegates[{Array.IndexOf(pins.ToArray(), evaluation.VersionId)}]", evaluation.Refusal.Message));
        }

        if (problems.Count > 0)
        {
            _logger.LogWarning("Agent catalog: {Count} delegate pin(s) refused, first code {Code}.", problems.Count, problems[0].Code);
            throw new AgentCatalogValidationException(problems[0].Code, problems);
        }
    }

    /// <summary>Checks the pin graph below a root for a cycle and for the tenant's depth limit.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="rootId">The root version id (a version that holds the pins, or a throw-away id at save).</param>
    /// <param name="pins">The root's direct pins.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="AgentCatalogValidationException">DELEGATION_CYCLE or DELEGATION_DEPTH.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Load the closure below the pins (bounded) and add a root node that pins them.
    /// 2. A cycle reachable from the root is DELEGATION_CYCLE.
    /// 3. The longest chain, counted in levels below the lead, must not exceed the tenant's setting (never above the hard maximum 3).
    /// </remarks>
    private async Task CheckGraphAsync(Guid tenantId, Guid rootId, IReadOnlyList<Guid> pins, CancellationToken cancellationToken)
    {
        var closure = await _graph.LoadClosureAsync(tenantId, pins, MaxGraphNodes, cancellationToken).ConfigureAwait(false);
        var nodes = closure.ToDictionary(n => n.VersionId, n => new DelegationGraphNode(n.VersionId, n.AgentId, n.Delegates, false, false, false));
        nodes[rootId] = new DelegationGraphNode(rootId, Guid.Empty, pins, false, false, false);
        if (DelegationGraph.HasCycle(nodes, rootId))
        {
            throw new AgentCatalogValidationException(DelegationCodes.Cycle, "The agents this agent may call form a loop: an agent would end up calling itself. Remove one of the pins.");
        }

        var limit = Math.Min((await _settings.GetAsync(tenantId, cancellationToken).ConfigureAwait(false)).MaxDelegationDepth, DelegationLimits.HardMaxDepth);
        var depth = DelegationGraph.MaxDepth(nodes, rootId);
        if (depth > limit)
        {
            throw new AgentCatalogValidationException(
                DelegationCodes.Depth,
                $"The agents this agent may call go {depth} levels deep, more than the limit of {limit}. Remove a pin, or ask an administrator to raise the limit (at most {DelegationLimits.HardMaxDepth}).");
        }
    }

    /// <summary>Turns loaded nodes into the Domain snapshot, deciding "writes" from the capability list.</summary>
    /// <param name="closure">The loaded nodes.</param>
    /// <param name="cancellationToken">Cancels the read of the capability list.</param>
    /// <returns>The snapshot by version id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load the cached capability list once (a failed read throws, so nothing is accepted unchecked).
    /// 2. A declaration needs a checker (writes, secure text, or unknown to the list) means the version writes; this is the same decision publish uses for maker-checker.
    /// </remarks>
    private async Task<IReadOnlyDictionary<Guid, DelegationGraphNode>> BuildSnapshotAsync(IReadOnlyList<DelegationNode> closure, CancellationToken cancellationToken)
    {
        var catalog = await _capabilities.GetAsync(cancellationToken).ConfigureAwait(false);
        return closure.ToDictionary(
            n => n.VersionId,
            n => new DelegationGraphNode(
                n.VersionId, n.AgentId, n.Delegates, n.HasWriteTool,
                n.Capabilities.Any(c => CapabilityRegistry.RequiresChecker(catalog.Find(c.CapabilityKey), c.AllowedOperations ?? Array.Empty<string>(), c.SecureTextAssetName)),
                n.CanAskPerson));
    }

    /// <summary>The refusals that need no extra read.</summary>
    /// <param name="node">The loaded callee.</param>
    /// <param name="callerAgentId">The calling agent, or null.</param>
    /// <param name="callerProjectId">The calling agent's project, or null.</param>
    /// <returns>The refusal, or null when these checks pass.</returns>
    private static DelegateRefusal? CheapRefusal(DelegationNode node, Guid? callerAgentId, Guid? callerProjectId)
    {
        if (callerAgentId is { } self && node.AgentId == self)
        {
            return new DelegateRefusal(DelegationCodes.SelfPin, "An agent cannot call itself, or another version of itself.");
        }

        if (node.Status != DefinitionStatus.Published || node.IsAgentArchived)
        {
            return new DelegateRefusal(DelegationCodes.NotPublished, "Only published versions of agents that are not archived can be called. Publish the agent version first.");
        }

        if (node.ProjectId is not null && node.ProjectId != callerProjectId)
        {
            return new DelegateRefusal(DelegationCodes.OtherProject, "An agent that belongs to another project cannot be called from this agent.");
        }

        if (string.IsNullOrWhiteSpace(node.InputSchemaJson) || string.IsNullOrWhiteSpace(node.OutputSchemaJson))
        {
            return new DelegateRefusal(DelegationCodes.NoSchema, "An agent can be called only when it has both an input schema and an output schema.");
        }

        return null;
    }

    /// <summary>The refusal for a version that is not in the tenant (the same for missing and foreign).</summary>
    /// <returns>The refusal.</returns>
    private static DelegateRefusal NotFound() => new(DelegationCodes.NotFound, "The agent version was not found.");

    /// <summary>Maps a read-only finding to its refusal text.</summary>
    /// <param name="finding">The finding.</param>
    /// <returns>The refusal with code DELEGATE_NOT_READ_ONLY.</returns>
    private static DelegateRefusal NotReadOnly(NotReadOnlyFinding finding) => new(
        DelegationCodes.NotReadOnly,
        finding.Reason switch
        {
            NotReadOnlyReason.WriteTool => "A called agent may only read and decide. This agent, or an agent it can call, has a tool that writes.",
            NotReadOnlyReason.WriteCapability => "A called agent may only read and decide. This agent, or an agent it can call, can click, type or otherwise write through a capability.",
            NotReadOnlyReason.AsksPerson => "A called agent may only read and decide. This agent, or an agent it can call, can ask a person.",
            _ => "A called agent may only read and decide, and this one could not be checked.",
        });
}
