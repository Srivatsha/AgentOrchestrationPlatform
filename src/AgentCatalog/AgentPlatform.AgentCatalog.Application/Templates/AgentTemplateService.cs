// File: AgentTemplateService.cs
// The starter agent templates mechanism (build-starter-agents phase 1, ADR 0002 sections 2.5 and 6): list the platform-shipped templates, show one for
// preview, and "use" one by COPYING it into the caller's tenant catalog as a Draft agent. Nothing here publishes: the copy goes through the existing
// IAgentCatalogWriter / IToolCatalogWriter, so every permission, content rule, limit and maker-checker rule applies exactly as for a hand-made agent,
// and publishing the copy later is the normal, separate act of a person holding agents.publish (tools.publish for a tool).
//   * Availability is DERIVED, never stored: a template is Available only when every engine it requires is registered (IRegisteredEngineSource,
//     the Runner-written catalog); otherwise it is Planned and "use" is refused with 409 naming the missing engines.
//   * Tenant, owner and author come from the validated caller (CatalogCallerGuard), never from the request.
//   * Tools: a template lists generic tools (no connection, no credential). An existing tenant tool for the same connector operation is reused
//     (never duplicated); otherwise a tenant-level draft tool is created. The agent draft can only pin PUBLISHED tool versions (the store refuses a
//     draft tool), so an unpublished tool is reported in the result and in the next steps, and the agent draft is still created.
//   * Provenance is recorded in the agent's description ("Created from template <id> version <n>."), so no schema change is needed.
//   * Connection templates (phase 2: Data Fetcher, Web Navigator): "use" takes connection ids (and a Credential asset NAME). ITemplateConnectionToolService first PLANS (reads only: count,
//     tenant, engine, approval, operations, asset), so a refusal happens before any agent or tool exists; after the agent is created it reuses or creates exactly the planned tools.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Templates;

/// <summary>Lists, previews and uses the shipped agent templates.</summary>
public interface IAgentTemplateService
{
    /// <summary>Lists every shipped template with its derived availability. Requires agents.view.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The templates ordered by id.</returns>
    Task<IReadOnlyList<AgentTemplateSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Gets one template in full. Requires agents.view.</summary>
    /// <param name="templateId">The template slug.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The detail.</returns>
    /// <exception cref="AgentCatalogNotFoundException">No template has that id.</exception>
    Task<AgentTemplateDetail> GetAsync(string templateId, CancellationToken cancellationToken);

    /// <summary>Copies a template into the caller's tenant as a Draft agent. Requires agents.manage; never publishes.</summary>
    /// <param name="templateId">The template slug.</param>
    /// <param name="request">Name, project, model alias and limit overrides.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <returns>The new agent, its draft version, how each tool was handled and what to do next.</returns>
    /// <exception cref="AgentCatalogNotFoundException">Unknown template, or a project outside the caller's tenant.</exception>
    /// <exception cref="AgentCatalogConflictException">The template is Planned (its engines are not registered).</exception>
    Task<UseAgentTemplateResult> UseAsync(string templateId, UseAgentTemplateRequest request, CancellationToken cancellationToken);
}

/// <summary>The default <see cref="IAgentTemplateService"/>.</summary>
public sealed class AgentTemplateService : IAgentTemplateService
{
    private readonly CatalogCallerGuard _guard;
    private readonly IRegisteredEngineSource _engines;
    private readonly IAgentCatalogWriter _agents;
    private readonly IToolCatalogWriter _toolWriter;
    private readonly IToolCatalogReader _toolReader;
    private readonly ITenantAgentSettingsService _settings;
    private readonly CatalogValidation _validation;
    private readonly AgentCatalogLimits _limits;
    private readonly ILogger<AgentTemplateService> _logger;
    private readonly ITemplateConnectionToolService _connectionTools;

    /// <summary>Creates the service.</summary>
    /// <param name="guard">Resolves the validated caller and checks permissions.</param>
    /// <param name="engines">The registered engines (availability).</param>
    /// <param name="agents">The agent writer the copy goes through.</param>
    /// <param name="toolWriter">The tool writer, for a tool the tenant does not have yet.</param>
    /// <param name="toolReader">The tool reader, to reuse a tenant tool for the same operation.</param>
    /// <param name="settings">The tenant's tool-call maximum.</param>
    /// <param name="validation">Content rules, run before anything is written.</param>
    /// <param name="limits">Catalog limits.</param>
    /// <param name="logger">Records uses and refusals.</param>
    /// <param name="connectionTools">Plans and applies the tools over the caller's connections (connection templates).</param>
    public AgentTemplateService(
        CatalogCallerGuard guard,
        IRegisteredEngineSource engines,
        IAgentCatalogWriter agents,
        IToolCatalogWriter toolWriter,
        IToolCatalogReader toolReader,
        ITenantAgentSettingsService settings,
        CatalogValidation validation,
        AgentCatalogLimits limits,
        ILogger<AgentTemplateService> logger,
        ITemplateConnectionToolService connectionTools)
    {
        _connectionTools = connectionTools;
        _guard = guard;
        _engines = engines;
        _agents = agents;
        _toolWriter = toolWriter;
        _toolReader = toolReader;
        _settings = settings;
        _validation = validation;
        _limits = limits;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.view.
    /// 2. Read the registered engines once.
    /// 3. Summarize every shipped template with its derived status.
    /// </remarks>
    public async Task<IReadOnlyList<AgentTemplateSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var engines = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        return AgentTemplateLoader.LoadAll().Select(t => Summarize(t, engines)).ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.view; find the template (unknown is not found).
    /// 2. Derive its status from the registered engines and return the full definition.
    /// </remarks>
    public async Task<AgentTemplateDetail> GetAsync(string templateId, CancellationToken cancellationToken)
    {
        await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var template = AgentTemplateLoader.Find(templateId) ?? throw new AgentCatalogNotFoundException();
        var engines = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        return new AgentTemplateDetail(
            Summarize(template, engines), template.Purpose, template.Instructions, template.InputSchemaJson, template.OutputSchemaJson,
            template.Limits, template.SuggestedModelAlias, template.MinimumTools, template.ExampleInputJson);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take tenant and user from the caller. Find the template (unknown is not found).
    /// 2. Refuse a Planned template (409): naming the missing engines when there are any; a shell with no instructions or schemas is refused even when its engines exist. Availability is read now, not cached.
    /// 2b. For a connection template, PLAN the connection tools (reads only): count, tenant, engine, approval, operations and Credential asset are checked now, so a refusal
    ///    (400 or 409 with a stable code, 404 for a missing or foreign connection) leaves no agent and no tool behind.
    /// 3. Build the agent draft from the template: instructions, schemas, alias, and limits (template defaults lowered to the tenant maximum and the
    ///    catalog bounds; explicit overrides kept as given), and validate it BEFORE anything is written, so a bad override leaves nothing behind.
    /// 4. Create the agent (the writer validates the project in the caller's tenant), with provenance in the description.
    /// 5. Resolve each template tool: reuse a tenant tool for the same connector operation, else create a tenant-level draft tool (when the caller lacks
    ///    tools.manage the tool is reported as not created instead of failing the copy). Pin only a Published tool version.
    /// 5b. Record every resolved tool (pinned or not) as an intended tool of the agent (agents.AgentTemplateTools), so publishing the agent without them is refused (TOOLS_NOT_PUBLISHED / TOOLS_NOT_IN_DRAFT).
    /// 6. Save the agent draft. If that fails, archive the new agent so no half-made agent stays in the list, and rethrow.
    /// 7. Return the ids, the tool outcomes and the next steps. Nothing is published.
    /// </remarks>
    public async Task<UseAgentTemplateResult> UseAsync(string templateId, UseAgentTemplateRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        var template = AgentTemplateLoader.Find(templateId) ?? throw new AgentCatalogNotFoundException();
        var engines = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var missing = MissingEngines(template, engines);
        if (missing.Count > 0)
        {
            _logger.LogWarning(
                "Agent templates: use of planned template {TemplateId} by user {UserId} in tenant {TenantId} refused; engines not registered: {Engines}.",
                template.TemplateId, userId, tenantId, string.Join(",", missing));
            throw new AgentCatalogConflictException(
                $"The template '{template.Name}' is Planned and cannot be used yet: these engines are not registered on this platform: {string.Join(", ", missing)}.");
        }

        if (IsShell(template))
        {
            _logger.LogWarning(
                "Agent templates: use of planned template {TemplateId} by user {UserId} in tenant {TenantId} refused; it has no instructions or schemas yet.",
                template.TemplateId, userId, tenantId);
            throw new AgentCatalogConflictException($"The template '{template.Name}' is Planned and cannot be used yet: it has no instructions or contracts.");
        }

        var plan = await _connectionTools.PlanAsync(tenantId, template, request, cancellationToken).ConfigureAwait(false);
        var tenantMaximum = (await _settings.GetAsync(tenantId, cancellationToken).ConfigureAwait(false)).ToLimits();
        var draft = new AgentDraft(
            template.Instructions,
            string.IsNullOrWhiteSpace(request.ModelAlias) ? template.SuggestedModelAlias : request.ModelAlias,
            request.MaxIterations ?? Math.Min(template.Limits.MaxIterations, _limits.MaxIterationsLimit),
            request.MaxContextTokens ?? Math.Min(template.Limits.MaxContextTokens, _limits.MaxContextTokensLimit),
            Array.Empty<Guid>(),
            request.MaxToolCallsPerResponse ?? Math.Min(template.Limits.MaxToolCallsPerResponse, tenantMaximum.MaxToolCallsPerResponse),
            request.MaxToolCallsPerNode ?? Math.Min(template.Limits.MaxToolCallsPerNode, tenantMaximum.MaxToolCallsPerNode),
            template.InputSchemaJson,
            template.OutputSchemaJson);
        var name = string.IsNullOrWhiteSpace(request.Name) ? template.Name : request.Name.Trim();
        var provenance = $"Created from template {template.TemplateId} version {template.TemplateVersion}.";
        var create = new CreateAgentRequest(request.ProjectId, name, $"{template.Description} {provenance}");
        _validation.ValidateCreateAgent(create);
        _validation.ValidateAgentDraft(draft, tenantMaximum);

        var agentId = await _agents.CreateAgentAsync(create, cancellationToken).ConfigureAwait(false);
        var used = new List<UsedTemplateTool>();
        var pinned = new List<Guid>();
        Guid draftVersionId;
        try
        {
            foreach (var tool in template.MinimumTools)
            {
                var outcome = await ResolveToolAsync(tenantId, tool, request.ProjectId, cancellationToken).ConfigureAwait(false);
                used.Add(outcome);
                if (outcome is { Pinned: true, ToolVersionId: { } versionId })
                {
                    pinned.Add(versionId);
                }
            }

            foreach (var outcome in await _connectionTools.ApplyAsync(tenantId, plan, request.ProjectId, cancellationToken).ConfigureAwait(false))
            {
                used.Add(outcome);
                if (outcome is { Pinned: true, ToolVersionId: { } versionId })
                {
                    pinned.Add(versionId);
                }
            }

            // Remember which tools this use intended (pinned or not), so publishing the agent cannot silently leave them out.
            var intendedToolIds = used.Where(u => u.ToolId is not null).Select(u => u.ToolId!.Value).Distinct().ToArray();
            if (intendedToolIds.Length > 0)
            {
                await _agents.RecordTemplateToolsAsync(agentId, intendedToolIds, cancellationToken).ConfigureAwait(false);
            }

            draftVersionId = await _agents.SaveDraftVersionAsync(agentId, draft with { ToolVersionIds = pinned }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The cleanup must finish even when the request was cancelled, so it does not use the request token. A tool created
            // before the failure stays as a harmless tenant-level draft (it is never published and the next use reuses it).
            await TryArchiveAsync(agentId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation(
            "Agent templates: user {UserId} in tenant {TenantId} used template {TemplateId} version {TemplateVersion}; agent {AgentId} draft {DraftVersionId} created.",
            userId, tenantId, template.TemplateId, template.TemplateVersion, agentId, draftVersionId);
        return new UseAgentTemplateResult(agentId, draftVersionId, template.TemplateId, template.TemplateVersion, used, NextSteps(template, used));
    }

    /// <summary>Builds the list view of a template with its derived status.</summary>
    /// <param name="template">The template.</param>
    /// <param name="engines">The registered engines.</param>
    /// <returns>The summary.</returns>
    private static AgentTemplateSummary Summarize(AgentTemplate template, AgentPlatform.AgentToolkit.Application.Manifests.RegisteredEngines engines)
    {
        var missing = MissingEngines(template, engines);
        return new AgentTemplateSummary(
            template.TemplateId, template.TemplateVersion, template.Name, template.Description, template.Category,
            missing.Count == 0 && !IsShell(template) ? AgentTemplateStatus.Available : AgentTemplateStatus.Planned,
            template.RequiredEngines, missing, template.MinimumTools.Select(t => t.ToolName).ToArray(),
            PropertySummary(template.InputSchemaJson), PropertySummary(template.OutputSchemaJson), template.ConnectionTools);
    }

    /// <summary>True for a Planned shell: a template with empty instructions or no schemas can never be used, whatever engines are registered.</summary>
    /// <param name="template">The template.</param>
    /// <returns>True when the template has no instructions, or no input or output schema.</returns>
    private static bool IsShell(AgentTemplate template) =>
        string.IsNullOrWhiteSpace(template.Instructions) || template.InputSchemaJson is null || template.OutputSchemaJson is null;

    /// <summary>Lists the required engines that are not registered.</summary>
    /// <param name="template">The template.</param>
    /// <param name="engines">The registered engines.</param>
    /// <returns>The missing engine ids, in the template's order.</returns>
    private static IReadOnlyList<string> MissingEngines(AgentTemplate template, AgentPlatform.AgentToolkit.Application.Manifests.RegisteredEngines engines) =>
        template.RequiredEngines.Where(e => !engines.IsEngineAvailable(e)).ToArray();

    /// <summary>Summarizes a schema's top-level properties as "name: type" (a trailing * marks a required one).</summary>
    /// <param name="schemaJson">The schema text, or null.</param>
    /// <returns>The entries, or empty for no schema.</returns>
    private static IReadOnlyList<string> PropertySummary(string? schemaJson)
    {
        if (schemaJson is null)
        {
            return Array.Empty<string>();
        }

        using var document = JsonDocument.Parse(schemaJson);
        var root = document.RootElement;
        var required = root.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(e => e.GetString()).ToHashSet()
            : new HashSet<string?>();
        if (!root.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<string>();
        }

        return properties.EnumerateObject().Select(p =>
        {
            var type = p.Value.TryGetProperty("type", out var t)
                ? (t.ValueKind == JsonValueKind.Array ? string.Join("|", t.EnumerateArray().Select(x => x.GetString())) : t.GetString())
                : "any";
            return $"{p.Name}{(required.Contains(p.Name) ? "*" : string.Empty)}: {type}";
        }).ToArray();
    }

    /// <summary>Reuses or creates the tenant tool for one template tool.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated caller).</param>
    /// <param name="tool">The template's tool.</param>
    /// <param name="projectId">The agent's project (tools of this project and tenant-wide tools may be reused).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>What happened to the tool.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Look through the tenant's non-archived tools visible (tenant-wide ones and the agent's own project's, never another project's) to the agent for one whose versions run the same connector operation,
    ///    are read-only and need no credential scope (names equal to the template's are checked first; at most 100 tools are inspected).
    /// 2. If found, reuse it and pin its newest Published version when it has one.
    /// 3. Otherwise create a tenant-level tool (a free name: the template's, else with a numeric suffix) and save its draft; it stays a draft.
    /// 4. A caller without tools.manage gets NotCreated instead of an error.
    /// </remarks>
    private async Task<UsedTemplateTool> ResolveToolAsync(Guid tenantId, AgentTemplateTool tool, Guid? projectId, CancellationToken cancellationToken)
    {
        // The list for a tenant-wide copy (projectId null) returns every project's tools, so keep only tenant-wide tools and the agent's own
        // project's tools: a tool of a project the caller cannot reach is never reused and never named in the result.
        var visible = (await _toolReader.ListAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false))
            .Where(t => t.ProjectId is null || t.ProjectId == projectId)
            .ToList();
        var ordered = visible
            .OrderByDescending(t => string.Equals(t.Name, tool.ToolName, StringComparison.Ordinal))
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .Take(100)
            .ToList();
        foreach (var summary in ordered)
        {
            var detail = await _toolReader.GetToolAsync(tenantId, summary.ToolId, cancellationToken).ConfigureAwait(false);
            var matching = detail?.Versions
                .Where(v => string.Equals(v.ConnectorType, tool.ConnectorType, StringComparison.Ordinal)
                            && string.Equals(v.EffectiveOperationKey, tool.OperationKey, StringComparison.Ordinal)
                            && v.SideEffect == ToolSideEffect.ReadOnly
                            && string.IsNullOrWhiteSpace(v.CredentialScopeName)
                            && !v.IsDefinitionBacked)
                .ToList();
            if (detail is null || matching is null || matching.Count == 0)
            {
                continue;
            }

            var published = matching.Where(v => v.Status == DefinitionStatus.Published).OrderByDescending(v => v.VersionNumber).FirstOrDefault();
            var chosen = published ?? matching.OrderByDescending(v => v.VersionNumber).First();
            return new UsedTemplateTool(summary.Name, summary.ToolId, chosen.ToolVersionId, "Reused", published is not null);
        }

        // UQ_Tools_Tenant_Name covers archived tools and other projects' tools, so the taken names come from the whole tenant (names only,
        // never returned to the caller).
        var taken = (await _toolReader.ListAsync(tenantId, null, true, cancellationToken).ConfigureAwait(false))
            .Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = FreeName(tool.ToolName, taken);
        try
        {
            Guid toolId;
            try
            {
                toolId = await _toolWriter.CreateToolAsync(new CreateToolRequest(null, name, tool.Description), cancellationToken).ConfigureAwait(false);
            }
            catch (AgentCatalogConflictException)
            {
                // A concurrent use took the name between the read and the write: retry once with the next free suffix.
                taken.Add(name);
                name = FreeName(tool.ToolName, taken);
                toolId = await _toolWriter.CreateToolAsync(new CreateToolRequest(null, name, tool.Description), cancellationToken).ConfigureAwait(false);
            }

            var versionId = await _toolWriter.SaveDraftVersionAsync(
                toolId,
                new ToolDraft(tool.ConnectorType, "{}", tool.InputSchemaJson, ToolSideEffect.ReadOnly, null, null, tool.OperationKey),
                cancellationToken).ConfigureAwait(false);
            return new UsedTemplateTool(name, toolId, versionId, "Created", false);
        }
        catch (AgentCatalogAuthorizationException)
        {
            return new UsedTemplateTool(tool.ToolName, null, null, "NotCreated", false);
        }
    }

    /// <summary>Picks a tool name not used by a visible tool: the wanted name, else name_2, name_3 and so on.</summary>
    /// <param name="wanted">The template's tool name.</param>
    /// <param name="taken">Names already used (case-insensitive).</param>
    /// <returns>A free name no longer than 64 characters.</returns>
    private static string FreeName(string wanted, HashSet<string> taken)
    {
        if (!taken.Contains(wanted))
        {
            return wanted;
        }

        for (var n = 2; ; n++)
        {
            var candidate = $"{wanted}_{n}";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Archives an agent whose copy failed, so no half-made agent is left; a failure here is logged, not thrown.</summary>
    /// <param name="agentId">The agent just created.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    private async Task TryArchiveAsync(Guid agentId, CancellationToken cancellationToken)
    {
        try
        {
            await _agents.ArchiveAgentAsync(agentId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Agent templates: could not archive agent {AgentId} after a failed template copy.", agentId);
        }
    }

    /// <summary>Writes the ordered next steps for the caller.</summary>
    /// <param name="template">The template used.</param>
    /// <param name="tools">How each tool was handled.</param>
    /// <returns>The steps, in the order they must be done.</returns>
    private static IReadOnlyList<string> NextSteps(AgentTemplate template, IReadOnlyList<UsedTemplateTool> tools)
    {
        var steps = new List<string>();
        // The FIRST step names every existing tool that is not pinned yet: publishing the agent is refused until they are published and in the draft.
        var toPublish = tools.Where(t => t.Outcome != "NotCreated" && !t.Pinned && t.ToolId is not null).ToList();
        if (toPublish.Count > 0)
        {
            steps.Add($"Publish these tools first: {string.Join(", ", toPublish.Select(t => t.ToolName))} (Agent Hub › Tools; needs the tools.publish permission).");
            steps.Add("Open the agent draft and add the published tools (the draft pins only published tools); publishing the agent is refused until they are in it.");
        }

        foreach (var tool in tools.Where(t => t.Outcome == "NotCreated"))
        {
            steps.Add($"Ask someone who can manage tools to create the tool '{tool.ToolName}' (see the template), publish it, then add it to the agent draft. The agent needs it to work.");
        }

        steps.Add("Open the agent draft and choose the model alias, and check the limits (iterations, context size, tool calls) suit your use.");
        steps.Add("Read the instructions and the input and output schemas; the copy is yours, so edit them if your documents or rules differ.");
        steps.Add("Publish the agent version (needs the agents.publish permission) when it is ready; nothing has been published for you.");
        return steps;
    }
}
