// File: AgentCatalogWriter.cs
// IAgentCatalogWriter: the agent rules of spec section 21. Every method re-checks its permission
// server-side (agents.manage to create, edit and archive; agents.publish to publish), takes the tenant
// and user only from the validated caller, validates project ids through IProjectValidator, and leaves
// persistence to the store. Publish is the security-sensitive path: it runs its validation inside the
// store's transaction on the locked draft (so the validated content is the published content), refuses
// a self-publish when any pinned tool writes or needs a credential scope (unless the tenant turned "Require a second person" off, build-simple-approvals), and logs the outcome.
// build-agents-as-tools: a draft also carries a Kind (validated against ref.AgentKinds) and delegate pins (judged by IDelegationValidator on save and again at publish).

using AgentPlatform.AgentCatalog.Application.Delegation;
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
    private readonly ICapabilityDeclarationService? _capabilities;
    private readonly IApprovalPolicy? _approvals;
    private readonly IDelegationValidator? _delegation;
    private readonly IAgentKindReader? _kinds;

    /// <summary>Creates the writer.</summary>
    /// <param name="store">The persistence port.</param>
    /// <param name="projects">Tenant-scoped project existence.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="validation">Content rules.</param>
    /// <param name="limits">Configured bounds (for alias normalization and the platform tool-call defaults).</param>
    /// <param name="settings">The tenant's tool-call maximum, which a version's caps are validated against on save and on publish.</param>
    /// <param name="logger">Records publishes and refusals.</param>
    /// <param name="capabilities">Judges capability declarations (build-capabilities-17a). Optional so older hand-built writers keep compiling; a writer without it REFUSES any declaration (fails closed) and saves agents with none.</param>
    /// <param name="approvals">The one approval policy (build-simple-approvals); null keeps the strict rule: a second person is required.</param>
    /// <param name="delegation">Judges delegate pins (build-agents-as-tools). Optional so older hand-built writers keep compiling; a writer without it REFUSES any delegate pin (fails closed).</param>
    /// <param name="kinds">Reads ref.AgentKinds (build-agents-as-tools). Optional; a writer without it accepts only the default kind (Reasoning) and refuses any other.</param>
    public AgentCatalogWriter(
        IAgentCatalogStore store,
        IProjectValidator projects,
        CatalogCallerGuard guard,
        CatalogValidation validation,
        AgentCatalogLimits limits,
        ITenantAgentSettingsService settings,
        ILogger<AgentCatalogWriter> logger,
        ICapabilityDeclarationService? capabilities = null,
        IApprovalPolicy? approvals = null,
        IDelegationValidator? delegation = null,
        IAgentKindReader? kinds = null)
    {
        _delegation = delegation;
        _kinds = kinds;
        _approvals = approvals;
        _capabilities = capabilities;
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
    /// 2b. When capabilities are declared (build-capabilities-17a): the agent must exist in the tenant (foreign = not found), then each declaration is judged (known capability, one connection each,
    ///    connection in the tenant, Active and of the right engine, operations Available, secure text asset resolves); the declarations replace the draft's.
    /// 2c. When a Kind is given (build-agents-as-tools) it must be an available kind with a runtime (ref.AgentKinds). When delegate pins are given, each is judged and the pin graph is checked for
    ///    cycles and the tenant's depth limit (DelegationValidator); null pins keep the draft's, a list replaces them.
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

        // Capability declarations (build-capabilities-17a): shape and facts are judged before the store opens its transaction; the SQL trigger repeats the tenant, presence and engine rules.
        var declarations = (normalized.Capabilities ?? Array.Empty<CapabilityDeclaration>()).ToArray();
        var delegatePins = (normalized.DelegateVersionIds ?? Array.Empty<Guid>()).Distinct().ToArray();
        if (normalized.Kind is { } requestedKind)
        {
            await RequireKindAsync(requestedKind, cancellationToken).ConfigureAwait(false);
        }

        if (declarations.Length > 0 || delegatePins.Length > 0)
        {
            var agent = await _store.FindAgentAsync(tenantId, agentId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            if (declarations.Length > 0)
            {
                await RequireCapabilitiesAsync(tenantId, agent.Agent.ProjectId, declarations, cancellationToken).ConfigureAwait(false);
            }

            if (delegatePins.Length > 0)
            {
                // Delegate pins (build-agents-as-tools): every pin is judged (published callee, same tenant, reach, schemas, self-pin, read-only over its whole graph), then cycle and depth.
                await RequireDelegatesAsync(tenantId, agentId, agent.Agent.ProjectId, delegatePins, cancellationToken).ConfigureAwait(false);
            }
        }

        if (normalized.DelegateVersionIds is not null)
        {
            normalized = normalized with { DelegateVersionIds = delegatePins };
        }

        normalized = normalized with { Capabilities = declarations };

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
    ///    pinned tool version Published, not archived and with a provider-safe name, and, when any tool writes or needs a credential scope,
    ///    judge the publisher with the one approval rule (refused only when they authored THIS version and the tenant requires a second person; a self-approval when it does not is marked for the audit record).
    /// 3b. Declared capabilities are judged again before the transaction, and a declared write operation (per ref.CapabilityOperations) or secure text joins the maker-checker rule (the author cannot publish).
    /// 3c. Delegate pins (build-agents-as-tools) are judged again before the transaction: each callee still Published, not archived, reachable, schema-complete and read-only over its whole graph, then no
    ///    cycle (DELEGATION_CYCLE) and not deeper than the tenant's limit (DELEGATION_DEPTH). A SQL trigger repeats "every delegate is Published".
    /// 4. The store sets Published, PublishedBy and PublishedAt; a SQL trigger repeats these rules.
    /// 5. When the version pins a definition-backed tool AND any Write tool, add the non-blocking warning READ_AND_WRITE_TOOLS_COMBINED, log it, and return it (S4 / C45).
    /// </remarks>
    public async Task<AgentPublishResult> PublishVersionAsync(Guid agentVersionId, string? expectedRowVersion, CancellationToken cancellationToken)
    {
        var warnings = new List<PublishWarning>();
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsPublish).ConfigureAwait(false);
        var expected = RowVersionToken.Parse(expectedRowVersion);
        var tenantMaximum = (await _settings.GetAsync(tenantId, cancellationToken).ConfigureAwait(false)).ToLimits();
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);

        // The tools a template use intended for this agent (empty for an agent not made from a template). A missing version is left to the store's not-found.
        var versionForIntent = await _store.FindVersionAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
        var intended = versionForIntent is null
            ? Array.Empty<IntendedTool>()
            : (await _store.FindIntendedToolsAsync(tenantId, versionForIntent.AgentId, cancellationToken).ConfigureAwait(false)).ToArray();

        // Declared capabilities are judged again now (a connection may have been archived since the draft was saved). The draft's row version is compared under the lock by the store,
        // so the declarations judged here are the ones published.
        // Whether they need a second person is decided from the capability list in the database (ref.CapabilityOperations.IsWrite), read now; the SQL trigger derives it again from the same table.
        var capabilitiesNeedChecker = false;
        if (versionForIntent is { Capabilities.Count: > 0 })
        {
            await RequireCapabilitiesAsync(tenantId, versionForIntent.ProjectId, versionForIntent.Capabilities!, cancellationToken).ConfigureAwait(false);
            capabilitiesNeedChecker = await _capabilities!.RequiresCheckerAsync(versionForIntent.Capabilities, cancellationToken).ConfigureAwait(false);
        }

        // Delegate pins (build-agents-as-tools) are judged again now: the callee agent may have been archived, its own graph may have grown, and the tenant's depth limit may have been lowered.
        // The draft's row version is compared under the lock by the store, so the pins judged here are the ones published.
        if (versionForIntent is { DelegateVersionIds.Count: > 0 })
        {
            await RequireDelegatesForPublishAsync(tenantId, versionForIntent, cancellationToken).ConfigureAwait(false);
        }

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

                // A declared write operation (browser click, type_into) or secure text needs a second person to publish, like a Write tool (owner decision 3, build-capabilities-17a).
                var toolsNeedChecker = tools.Any(t => MakerCheckerRule.ToolRequiresChecker(t.SideEffect == ToolSideEffect.Write, t.CredentialScopeName));
                // The one approval rule (build-simple-approvals): only the author of THIS agent version is refused, and only while the tenant requires a second person. The older rule that
                // the publisher must not have authored a pinned tool is gone.
                if ((toolsNeedChecker || capabilitiesNeedChecker)
                    && _approvals.JudgeOrStrict(requireSecondPerson, userId, new[] { version.AuthoredBy }) == ApprovalVerdict.Refused)
                {
                    throw toolsNeedChecker
                        ? new AgentCatalogMakerCheckerException()
                        : new AgentCatalogMakerCheckerException(
                            "The author of this version cannot publish it: it declares a capability that writes (click, type) or uses secure text, so a different person must publish it.");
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

    /// <summary>Judges capability declarations; a writer built without the declaration service refuses any declaration (fail closed).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">The agent's project, or null.</param>
    /// <param name="declarations">The declarations.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="AgentCatalogValidationException">A declaration is refused (stable code, plain text).</exception>
    /// <remarks>
    /// Steps:
    /// 1. No service wired means declarations cannot be judged: refuse with CAPABILITIES_UNAVAILABLE.
    /// 2. Otherwise the declaration service checks shape and facts.
    /// </remarks>
    private Task RequireCapabilitiesAsync(Guid tenantId, Guid? projectId, IReadOnlyList<CapabilityDeclaration> declarations, CancellationToken cancellationToken) =>
        _capabilities is null
            ? throw new AgentCatalogValidationException("CAPABILITIES_UNAVAILABLE", "Capabilities cannot be checked on this host, so they cannot be saved.")
            : _capabilities.ValidateAsync(tenantId, projectId, declarations, cancellationToken);

    /// <summary>Requires a kind to be an available one with a runtime.</summary>
    /// <param name="kind">The requested kind.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="AgentCatalogValidationException">AGENT_KIND_UNKNOWN or AGENT_KIND_NOT_AVAILABLE.</exception>
    /// <remarks>
    /// Steps:
    /// 1. With no kind reader wired, only the default kind (Reasoning) is accepted (fail closed).
    /// 2. Otherwise read ref.AgentKinds and apply AgentKinds.RefusalFor (the list is data; code only knows which kinds have a runtime).
    /// </remarks>
    private async Task RequireKindAsync(string kind, CancellationToken cancellationToken)
    {
        string? refusal;
        if (_kinds is null)
        {
            refusal = string.Equals(kind, AgentKinds.Reasoning, StringComparison.Ordinal) ? null : AgentKinds.NotAvailableCode;
        }
        else
        {
            refusal = AgentKinds.RefusalFor(await _kinds.ListAsync(cancellationToken).ConfigureAwait(false), kind);
        }

        if (refusal is not null)
        {
            throw new AgentCatalogValidationException(
                refusal, refusal == AgentKinds.UnknownCode ? "This agent kind is not known." : "This agent kind is not available yet. Choose a kind that is available.");
        }
    }

    /// <summary>Judges the delegate pins of a draft being saved; a writer built without the validator refuses any pin (fail closed).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="projectId">The agent's project, or null.</param>
    /// <param name="pins">The pins (distinct, at least one).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>A task that completes when every pin is acceptable.</returns>
    private Task RequireDelegatesAsync(Guid tenantId, Guid agentId, Guid? projectId, IReadOnlyList<Guid> pins, CancellationToken cancellationToken) =>
        _delegation is null
            ? throw new AgentCatalogValidationException("DELEGATION_UNAVAILABLE", "Called agents cannot be checked on this host, so they cannot be saved.")
            : _delegation.ValidatePinsAsync(tenantId, agentId, projectId, pins, cancellationToken);

    /// <summary>Judges a draft's delegate pins again at publish; a writer built without the validator refuses (fail closed).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="version">The draft.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>A task that completes when the pins are still acceptable.</returns>
    private Task RequireDelegatesForPublishAsync(Guid tenantId, AgentVersionDefinition version, CancellationToken cancellationToken) =>
        _delegation is null
            ? throw new AgentCatalogValidationException("DELEGATION_UNAVAILABLE", "Called agents cannot be checked on this host, so this version cannot be published.")
            : _delegation.ValidateForPublishAsync(tenantId, version, cancellationToken);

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
