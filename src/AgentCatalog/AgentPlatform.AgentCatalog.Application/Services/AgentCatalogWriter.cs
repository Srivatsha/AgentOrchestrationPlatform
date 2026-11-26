// File: AgentCatalogWriter.cs
// IAgentCatalogWriter: the agent rules of spec section 21. Every method re-checks its permission
// server-side (agents.manage to create, edit and archive; agents.publish to publish), takes the tenant
// and user only from the validated caller, validates project ids through IProjectValidator, and leaves
// persistence to the store. Publish is the security-sensitive path: it runs its validation inside the
// store's transaction on the locked draft (so the validated content is the published content), refuses
// a self-publish when any pinned tool writes or needs a credential scope, and logs the outcome.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Creates, edits, publishes and archives agents.</summary>
public sealed class AgentCatalogWriter : IAgentCatalogWriter
{
    private readonly IAgentCatalogStore _store;
    private readonly IProjectValidator _projects;
    private readonly CatalogCallerGuard _guard;
    private readonly CatalogValidation _validation;
    private readonly AgentCatalogLimits _limits;
    private readonly ITenantAgentSettingsService _settings;
    private readonly ILogger<AgentCatalogWriter> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="store">The persistence port.</param>
    /// <param name="projects">Tenant-scoped project existence.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="validation">Content rules.</param>
    /// <param name="limits">Configured bounds (for alias normalization and the platform tool-call defaults).</param>
    /// <param name="settings">The tenant's tool-call maximum, which a version's caps are validated against on save and on publish.</param>
    /// <param name="logger">Records publishes and refusals.</param>
    public AgentCatalogWriter(
        IAgentCatalogStore store,
        IProjectValidator projects,
        CatalogCallerGuard guard,
        CatalogValidation validation,
        AgentCatalogLimits limits,
        ITenantAgentSettingsService settings,
        ILogger<AgentCatalogWriter> logger)
    {
        _store = store;
        _projects = projects;
        _guard = guard;
        _validation = validation;
        _limits = limits;
        _settings = settings;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take tenant and owner from the caller.
    /// 2. Validate the name and description.
    /// 3. When a project is named, require it to exist in the caller's tenant (foreign = missing = not found).
    /// 4. Insert and return the new id.
    /// </remarks>
    public async Task<Guid> CreateAgentAsync(CreateAgentRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        _validation.ValidateCreateAgent(request);
        if (request.ProjectId is { } projectId && !await _projects.ProjectExistsAsync(projectId).ConfigureAwait(false))
        {
            throw new AgentCatalogNotFoundException();
        }

        var normalized = request with { Name = request.Name.Trim() };
        return await _store.InsertAgentAsync(tenantId, userId, normalized, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take tenant and author from the caller.
    /// 2. Read the tenant's tool-call maximum; fill omitted caps with the platform default lowered to that maximum; treat a blank schema as none; validate the draft
    ///    content (limits, alias, tool list shape, caps against the tenant maximum, and the input and output contract schemas: JSON Schema subset,
    ///    no secret-like content, object-typed input root) and normalize the alias spelling.
    /// 3. The store, in one transaction under a per-agent lock, finds the agent in the tenant, refuses an
    ///    archived one, checks every tool version belongs to the tenant (and the agent's project scope) and is neither
    ///    a Draft nor archived, then updates the existing draft or inserts the next version number, and sets AuthoredBy to the caller.
    /// </remarks>
    public async Task<Guid> SaveDraftVersionAsync(Guid agentId, AgentDraft draft, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        var tenantMaximum = (await _settings.GetAsync(tenantId, cancellationToken).ConfigureAwait(false)).ToLimits();
        var defaults = _limits.PlatformDefaults().MinWith(tenantMaximum);
        // A blank schema text means "no schema" for a form that sends an empty field; anything else is judged as written.
        draft = draft with
        {
            InputSchemaJson = string.IsNullOrWhiteSpace(draft.InputSchemaJson) ? null : draft.InputSchemaJson,
            OutputSchemaJson = string.IsNullOrWhiteSpace(draft.OutputSchemaJson) ? null : draft.OutputSchemaJson,
        };
        _validation.ValidateAgentDraft(draft, tenantMaximum);
        var normalized = draft with
        {
            ModelAlias = draft.ModelAlias is null ? null : CanonicalAlias(draft.ModelAlias),
            ToolVersionIds = (draft.ToolVersionIds ?? Array.Empty<Guid>()).ToArray(),
            MaxToolCallsPerResponse = draft.MaxToolCallsPerResponse ?? defaults.MaxToolCallsPerResponse,
            // A per-response value above the defaulted per-node cap raises it, so an omitted per-node cap never contradicts a supplied per-response one.
            MaxToolCallsPerNode = draft.MaxToolCallsPerNode ?? Math.Max(defaults.MaxToolCallsPerNode, draft.MaxToolCallsPerResponse ?? 0),
        };
        _validation.ValidateAgentDraft(normalized, tenantMaximum);

        // The contract schemas (ADR 0002) were validated by ValidateAgentDraft above (and are validated again at publish): JSON Schema subset,
        // no secret-like content, an object-typed input root. A null schema (schema-less agent) always saves.
        return await _store.SaveDraftAsync(tenantId, agentId, userId, normalized, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.publish for the validated caller, then parse the expected row version (missing = precondition
    ///    required, malformed = validation error).
    /// 2. The store locks the draft in the caller's tenant (missing or foreign = not found; not a draft = conflict) and
    ///    compares the row version under that lock (a stale token = conflict, nothing changed).
    /// 3. Inside that transaction: re-validate limits, alias and the tool-call caps against the tenant maximum read just before, require every
    ///    pinned tool version Published, not archived and with a provider-safe name, refuse the author when any tool writes or
    ///    needs a credential scope (maker-checker), and refuse the publisher when they authored any pinned tool version that
    ///    writes or needs a credential scope.
    /// 4. The store sets Published, PublishedBy and PublishedAt; a SQL trigger repeats these rules.
    /// 5. When the version pins a definition-backed tool AND any Write tool, add the non-blocking warning READ_AND_WRITE_TOOLS_COMBINED, log it, and return it (S4 / C45).
    /// </remarks>
    public async Task<AgentPublishResult> PublishVersionAsync(Guid agentVersionId, string? expectedRowVersion, CancellationToken cancellationToken)
    {
        var warnings = new List<PublishWarning>();
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsPublish).ConfigureAwait(false);
        var expected = RowVersionToken.Parse(expectedRowVersion);
        var tenantMaximum = (await _settings.GetAsync(tenantId, cancellationToken).ConfigureAwait(false)).ToLimits();

        // The tools a template use intended for this agent (empty for an agent not made from a template). A missing version is left to the store's not-found.
        var versionForIntent = await _store.FindVersionAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
        var intended = versionForIntent is null
            ? Array.Empty<IntendedTool>()
            : (await _store.FindIntendedToolsAsync(tenantId, versionForIntent.AgentId, cancellationToken).ConfigureAwait(false)).ToArray();
        try
        {
            await _store.PublishAsync(tenantId, agentVersionId, userId, expected, (version, tools) =>
            {
                _validation.ValidateAgentDraft(new AgentDraft(
                    version.SystemInstructions, version.ModelAlias, version.MaxIterations, version.MaxContextTokens, version.ToolVersionIds,
                    version.MaxToolCallsPerResponse, version.MaxToolCallsPerNode,
                    version.InputSchemaJson, version.OutputSchemaJson, version.ToolResultWindow), tenantMaximum);

                RequireIntendedToolsPinned(intended, tools);

                if (tools.Any(t => t.IsArchived))
                {
                    throw new AgentCatalogValidationException(
                        "A pinned tool has been archived. Save a new draft without it (or with a current tool) before publishing.");
                }

                if (tools.FirstOrDefault(t => t.AvailabilityRefusalCode is not null) is { } unavailable)
                {
                    throw new AgentCatalogValidationException(
                        unavailable.AvailabilityRefusalCode!,
                        $"A pinned tool cannot be published into an agent version: {unavailable.AvailabilityRefusalMessage} Save a new draft without it before publishing.");
                }

                if (tools.Any(t => ToolNameRule.IsResultToolName(t.ToolName)))
                {
                    throw new AgentCatalogValidationException(
                        "TOOL_NAME_RESERVED", $"A pinned tool is named '{ToolNameRule.ReservedResultToolName}', which is reserved for the built-in result tool. Rename that tool, then publish.");
                }

                if (tools.Any(t => !ToolNameRule.IsProviderSafe(t.ToolName)))
                {
                    throw new AgentCatalogValidationException(
                        $"A pinned tool's name must match {ToolNameRule.Pattern} (letters, digits, underscore and hyphen, up to 64 characters) so every model provider accepts it.");
                }

                var unpublished = tools.Where(t => t.Status != DefinitionStatus.Published).ToList();
                if (unpublished.Count > 0 || tools.Count != version.ToolVersionIds.Count)
                {
                    throw new AgentCatalogValidationException(
                        "Every pinned tool version must exist in this tenant and be Published before the agent version can be published.");
                }

                var needsChecker = tools.Any(t => MakerCheckerRule.ToolRequiresChecker(t.SideEffect == ToolSideEffect.Write, t.CredentialScopeName));
                if (MakerCheckerRule.IsViolation(userId, version.AuthoredBy, needsChecker))
                {
                    throw new AgentCatalogMakerCheckerException();
                }

                if (tools.Any(t => MakerCheckerRule.IsPublisherAuthoredToolViolation(
                        userId, t.AuthoredBy, t.SideEffect == ToolSideEffect.Write, t.CredentialScopeName)))
                {
                    throw new AgentCatalogMakerCheckerException(
                        "You authored a pinned tool version that writes or needs a credential scope, so a different person must publish this agent version.");
                }

                warnings.Clear();
                if (tools.Any(t => t.IsDefinitionBacked) && tools.Any(t => t.SideEffect == ToolSideEffect.Write))
                {
                    warnings.Add(new PublishWarning(
                        ReadAndWriteToolsCombinedCode,
                        "This agent reads connector data through a definition-backed tool and also has a tool that writes. Data read by the first can reach the second through the model. Check that this combination is intended."));
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AgentCatalogConflictException ex)
        {
            _logger.LogWarning(
                "Agent catalog: publish of agent version {AgentVersionId} by {UserId} in tenant {TenantId} refused: {Reason}",
                agentVersionId, userId, tenantId, ex.Message);
            throw;
        }
        catch (AgentCatalogToolsNotReadyException ex)
        {
            _logger.LogWarning(
                "Agent catalog: publish of agent version {AgentVersionId} by {UserId} in tenant {TenantId} refused with {Code}: {ToolCount} intended tool(s) not ready.",
                agentVersionId, userId, tenantId, ex.Code, ex.Tools.Count);
            throw;
        }
        catch (AgentCatalogMakerCheckerException)
        {
            _logger.LogWarning(
                "Agent catalog: maker-checker refused publish of agent version {AgentVersionId} by {UserId} (author of the version or of a pinned tool) in tenant {TenantId}.",
                agentVersionId, userId, tenantId);
            throw;
        }

        _logger.LogInformation(
            "Agent catalog: agent version {AgentVersionId} published by {UserId} in tenant {TenantId}.",
            agentVersionId, userId, tenantId);
        foreach (var warning in warnings)
        {
            _logger.LogWarning(
                "Agent catalog: agent version {AgentVersionId} published by {UserId} in tenant {TenantId} with warning {WarningCode}: a definition-backed tool and a Write tool are pinned together.",
                agentVersionId, userId, tenantId, warning.Code);
        }

        return new AgentPublishResult(warnings.ToArray());
    }

    /// <summary>Refuses a publish that would leave out tools a template use intended for the agent.</summary>
    /// <param name="intended">The agent's intended tools (empty when it was not made from a template).</param>
    /// <param name="pinned">The tool versions the draft pins.</param>
    /// <exception cref="AgentCatalogToolsNotReadyException">TOOLS_NOT_PUBLISHED or TOOLS_NOT_IN_DRAFT.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Take the intended tools whose tool is not among the pinned versions' tools (so an agent with intended tools and no pins is always refused).
    /// 2. If any of those has a newest version that is not Published, refuse TOOLS_NOT_PUBLISHED naming exactly those tools.
    /// 3. Otherwise, if any remain (all published but not pinned), refuse TOOLS_NOT_IN_DRAFT naming them.
    /// </remarks>
    private static void RequireIntendedToolsPinned(IReadOnlyList<IntendedTool> intended, IReadOnlyList<ToolVersionDefinition> pinned)
    {
        if (intended.Count == 0)
        {
            return;
        }

        var pinnedToolIds = pinned.Select(t => t.ToolId).ToHashSet();
        var missing = intended.Where(t => !pinnedToolIds.Contains(t.ToolId)).ToList();
        var drafts = missing.Where(t => !string.Equals(t.LatestStatus, nameof(DefinitionStatus.Published), StringComparison.Ordinal)).ToList();
        if (drafts.Count > 0)
        {
            throw new AgentCatalogToolsNotReadyException(
                AgentCatalogToolsNotReadyException.NotPublishedCode,
                drafts.Count == 1
                    ? "1 tool is still Draft and would not be included: publish it first (Agent Hub › Tools), then publish the agent."
                    : $"{drafts.Count} tools are still Draft and would not be included: publish them first (Agent Hub › Tools), then publish the agent.",
                drafts.Select(t => new NotReadyTool(t.ToolId, t.Name)).ToArray());
        }

        if (missing.Count > 0)
        {
            throw new AgentCatalogToolsNotReadyException(
                AgentCatalogToolsNotReadyException.NotInDraftCode,
                missing.Count == 1
                    ? "1 published tool from the template is not in this draft: add it to the agent, then publish."
                    : $"{missing.Count} published tools from the template are not in this draft: add them to the agent, then publish.",
                missing.Select(t => new NotReadyTool(t.ToolId, t.Name)).ToArray());
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take the tenant from the caller.
    /// 2. The store requires the agent in the tenant and records each tool of the same tenant once.
    /// </remarks>
    public async Task RecordTemplateToolsAsync(Guid agentId, IReadOnlyCollection<Guid> toolIds, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        await _store.AddTemplateToolsAsync(tenantId, agentId, toolIds, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The warning code returned when an agent version pins a definition-backed tool and a Write tool (S4 / C45).</summary>
    public const string ReadAndWriteToolsCombinedCode = "READ_AND_WRITE_TOOLS_COMBINED";

    /// <inheritdoc />
    public async Task ArchiveAgentAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        await _store.ArchiveAsync(tenantId, agentId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Agent catalog: agent {AgentId} archived by {UserId} in tenant {TenantId}.", agentId, userId, tenantId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take the tenant from the caller.
    /// 2. Validate the name and description with the same rules as create (non-blank name of at most 200 characters after trimming,
    ///    description at most 1000); a null name or description is "keep" and is not validated.
    /// 3. The store, under a row lock in the tenant, refuses a missing or other tenant's agent (not found) and an archived one (conflict),
    ///    and writes only when the trimmed values differ. Agent names are not unique today (create does not enforce it either).
    /// 4. Log the rename by agent id only (names are not logged).
    /// </remarks>
    public async Task UpdateAgentAsync(Guid agentId, string? name, string? description, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        _validation.ValidateCreateAgent(new CreateAgentRequest(null, name ?? "unchanged", description));
        await _store.UpdateAgentAsync(tenantId, agentId, name?.Trim(), description?.Trim(), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Agent catalog: agent {AgentId} updated by {UserId} in tenant {TenantId}.", agentId, userId, tenantId);
    }

    /// <summary>Returns the configured spelling of an alias already known to be valid.</summary>
    private string CanonicalAlias(string alias) =>
        _limits.ModelAliases.First(a => string.Equals(a, alias, StringComparison.OrdinalIgnoreCase));
}
