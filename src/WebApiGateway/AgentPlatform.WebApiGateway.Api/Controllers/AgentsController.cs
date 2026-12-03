// File: AgentsController.cs
// Updated 2026-11-13 (integration of build-agent-tool-calling with build-admin-users): the tenant-administrator
// check uses the single IProjectAccessPolicy that build-admin-users introduced in place of IProjectAccessResolver.
// HTTP entry point for reusable Agent definitions (spec section 21). It holds no business logic: it
// resolves the tenant from the validated caller, calls IAgentCatalogReader / IAgentCatalogWriter, and
// CatalogControllerBase maps their exceptions. Authorization is a named policy on every action, each
// backed by PermissionAuthorizationHandler (database personas), and the writer re-checks the same
// permission server-side:
//   agents.view    - every read
//   agents.manage  - create, save draft, archive
//   agents.publish - publish a version (the service also applies maker-checker); the request carries
//                    the version's ETag as If-Match, so exactly the reviewed content is published
// GET and PUT /api/v1/agents/settings (amended 2026-11-12, build-agent-tool-calling) read and change the
// tenant-wide maximum for agent tool calls. Policy agents.manage AND the caller must be a tenant
// administrator (the same rule as the tenant LLM settings: Project Owner also holds agents.manage, so the
// permission alone is not enough); the tenant and the actor come from the validated token only.
// GET /api/v1/agents/{agentId}/usage (build-library-console) is a read needing agents.view: the workflow versions that pin
// the agent, with workflows in projects the caller cannot reach silently omitted, and a truncated flag when the reader's cap was reached.
// List and read withhold the project NAME of an agent whose project the caller cannot reach (security review, build-library-console).
// build-capabilities-17a: the draft body and the version reads carry "capabilities" ([{ capabilityKey, connectionId, allowedOperations[], secureTextAssetName? }]). Every draft save (with or without
// capabilities), and the read or publish of a version that has them, need the caller to reach the agent's project (otherwise the same 404); the detail read hides them from a caller who cannot.
// The save audit records only a count and a needs-a-second-person flag. A declared write operation or secure text makes the author unable to publish (409 MAKER_CHECKER).
// build-agents-as-tools (17.1b-1): the draft body carries "kind" and "delegateVersionIds" (null keeps the draft's pins); GET versions/{id}/delegates, GET callable?forAgentId= (the picker),
// PUT/DELETE versions/{id}/delegates/{delegateVersionId} (agents.manage, audited catalog.agent.delegate-added/removed) and PUT settings/delegation (tenant administrator) are thin calls to the
// delegate catalog, writer and settings service; every route that names a version or agent needs the caller to reach its project (otherwise the same 404). Refusal codes are in the problem "code".
// 17.1b-2: GET kinds (agents.view, reference data only) returns ref.AgentKinds { code, shortLabel, label, description, isAvailable, sortOrder } so the Console can draw a kind chip per agent and per delegate.
// The tenant, owner and author are never request fields. A missing record and another tenant's record
// return the identical 404. Running an agent is build-agent-invoke, not here.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using System.Security.Claims;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Agents and their versions: list, read, create, draft, publish, archive.</summary>
[ApiController]
[Route("api/v1/agents")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class AgentsController : CatalogControllerBase
{
    private readonly IAgentCatalogReader _reader;
    private readonly IAgentCatalogWriter _writer;
    private readonly IProjectValidator _projects;
    private readonly ITenantContextAccessor _tenant;
    private readonly ITenantAgentSettingsService _settings;
    private readonly AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy _access;
    private readonly IAgentUsageReader _usage;
    private readonly CallerProjectAccess _projectAccess;
    private readonly ICapabilityDeclarationService _capabilities;
    private readonly AgentPlatform.ProjectsService.Application.Interfaces.IProjectReader _projectReader;
    private readonly IAgentDelegateCatalog _delegateCatalog;
    private readonly IAgentDelegateWriter _delegateWriter;
    private readonly ITenantDelegationSettingsService _delegationSettings;
    private readonly IAgentKindReader _kinds;

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Catalog reads.</param>
    /// <param name="writer">Catalog writes.</param>
    /// <param name="projects">Tenant-scoped project existence, for the list filter.</param>
    /// <param name="tenant">The ambient tenant, populated from validated claims.</param>
    /// <param name="settings">The tenant's tool-call maximum.</param>
    /// <param name="access">Answers whether the caller is a tenant administrator (the settings routes' extra rule).</param>
    /// <param name="usage">Finds the workflow versions that pin an agent version (the "where used" read).</param>
    /// <param name="projectAccess">The caller's project access, used to omit workflows in projects the caller cannot reach.</param>
    /// <param name="capabilities">Decides, from the capability list in the database, whether a declaration needs a second person to publish (for the audit record).</param>
    /// <param name="projectReader">Resolves the project name shown beside each workflow in the usage list (required: a missing reader must fail at startup, not silently drop project names).</param>
    /// <param name="delegateCatalog">Lists callable agents and shows a version's pinned delegates (build-agents-as-tools).</param>
    /// <param name="delegateWriter">Adds and removes a delegate pin on a draft (build-agents-as-tools).</param>
    /// <param name="delegationSettings">Sets the tenant's delegation depth limit (build-agents-as-tools).</param>
    /// <param name="kinds">Reads the agent kinds reference data (build-agents-as-tools 17.1b-2).</param>
    public AgentsController(
        IAgentCatalogReader reader,
        IAgentCatalogWriter writer,
        IProjectValidator projects,
        ITenantContextAccessor tenant,
        ITenantAgentSettingsService settings,
        AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy access,
        IAgentUsageReader usage,
        CallerProjectAccess projectAccess,
        ICapabilityDeclarationService capabilities,
        AgentPlatform.ProjectsService.Application.Interfaces.IProjectReader projectReader,
        IAgentDelegateCatalog delegateCatalog,
        IAgentDelegateWriter delegateWriter,
        ITenantDelegationSettingsService delegationSettings,
        IAgentKindReader kinds)
    {
        _kinds = kinds;
        _delegateCatalog = delegateCatalog;
        _delegateWriter = delegateWriter;
        _delegationSettings = delegationSettings;
        _capabilities = capabilities;
        _projectReader = projectReader ?? throw new ArgumentNullException(nameof(projectReader));
        _usage = usage;
        _projectAccess = projectAccess;
        _reader = reader;
        _writer = writer;
        _projects = projects;
        _tenant = tenant;
        _settings = settings;
        _access = access;
    }

    /// <summary>Lists the tenant's non-archived agents, optionally those of one project plus tenant-wide ones.</summary>
    /// <param name="projectId">Optional project filter; an unknown or foreign project is 404.</param>
    /// <param name="page">1-based page (default 1).</param>
    /// <param name="pageSize">Rows per page, 1 to 100 (default 25).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with <c>{ items, totalCount, page, pageSize }</c>, ordered by name then id.</returns>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List([FromQuery] Guid? projectId, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (projectId is { } id && !await _projects.ProjectExistsAsync(id).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        // The page is cut in the data query (count + OFFSET/FETCH); only that page's project names are masked.
        var (number, size) = AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.Normalize(page, pageSize);
        var result = await _reader.ListPageAsync(_tenant.Current.Value, projectId, number, size, cancellationToken).ConfigureAwait(false);
        var shown = new List<AgentSummary>(result.Items.Count);
        foreach (var agent in result.Items)
        {
            shown.Add(await MaskProjectNameAsync(agent, cancellationToken).ConfigureAwait(false));
        }

        return Ok(AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.From(shown, result.TotalCount, number, size));
    });

    /// <summary>Gets one agent with all of its versions.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{agentId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid agentId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var detail = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
        if (detail is null)
        {
            return NotFoundProblem();
        }

        // build-capabilities-17a: declared capabilities name connections, so a caller who cannot reach the agent's project sees the versions without them.
        if (!await _projectAccess.CanAccessAsync(detail.Agent.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            detail = detail with { Versions = detail.Versions.Select(v => v with { Capabilities = Array.Empty<CapabilityDeclaration>(), DelegateVersionIds = Array.Empty<Guid>() }).ToArray() };
        }

        return Ok(detail with { Agent = await MaskProjectNameAsync(detail.Agent, cancellationToken).ConfigureAwait(false) });
    });

    /// <summary>Hides the project NAME of an agent whose project the caller cannot reach (security review, build-library-console).</summary>
    /// <param name="agent">The agent summary.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The summary unchanged when the caller may reach its project (or it has none); otherwise with ProjectName null.</returns>
    /// <remarks>Agents are tenant-scoped until build-agent-sharing, so the row and its project id stay visible as before; only the
    /// name, which the projects list itself never shows to a non-member, is withheld.</remarks>
    /// <remarks>
    /// Steps:
    /// 1. A tenant-wide agent (no project) is shown as is.
    /// 2. Ask the project access policy whether the caller reaches the agent's project.
    /// 3. If not, withhold the project name AND the delegate count (17.1b-2: pins are project data, the same rule as the version's DelegateVersionIds); the kind is reference data and stays.
    /// </remarks>
    private async Task<AgentSummary> MaskProjectNameAsync(AgentSummary agent, CancellationToken cancellationToken) =>
        agent.ProjectId is null || await _projectAccess.CanAccessAsync(agent.ProjectId, cancellationToken).ConfigureAwait(false)
            ? agent
            : agent with { ProjectName = null, DelegateCount = 0 };

    /// <summary>Lists the workflow versions that pin any version of the agent ("where used"). Read-only.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="AgentUsageHttpResponse"/>; 404 for a missing or other-tenant agent.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the agent in the caller's tenant (missing or foreign is the same 404); collect all its version ids.
    /// 2. Ask the usage reader for the tenant's workflow versions whose agent.invoke nodes pin one of them, restricted in the query to
    ///    the projects the caller may reach (member or tenant Admin; no-project workflows always), so the reader's cap counts only visible rows.
    /// 3. Check each row again (defence in depth): a workflow in a project the caller cannot reach is omitted, never a different status, no count.
    /// 4. Map to the response, adding each pinned agent version's number and the reader's Truncated flag.
    /// </remarks>
    [HttpGet("{agentId:guid}/usage")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetUsage(Guid agentId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var detail = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
        if (detail is null)
        {
            return NotFoundProblem();
        }

        var numbers = detail.Versions.ToDictionary(v => v.AgentVersionId, v => v.VersionNumber);
        var filter = await _projectAccess.GetListFilterAsync(cancellationToken).ConfigureAwait(false);
        var found = await _usage.FindWorkflowVersionsPinningAsync(_tenant.Current.Value, numbers.Keys.ToArray(), filter, cancellationToken).ConfigureAwait(false);
        var visible = new List<AgentWorkflowUsageHttpDto>();
        var projectNames = new Dictionary<Guid, string>();
        foreach (var row in found.Workflows)
        {
            if (!await _projectAccess.CanAccessAsync(row.ProjectId, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            // Workflow names repeat across projects, so each row names its project; the row passed the access check above,
            // so releasing the name of this (reachable) project is safe. Names are looked up once per project.
            string? projectName = null;
            if (row.ProjectId is { } rowProject)
            {
                if (!projectNames.TryGetValue(rowProject, out projectName))
                {
                    projectName = (await _projectReader.FindAsync(rowProject).ConfigureAwait(false))?.Name;
                    if (projectName is not null)
                    {
                        projectNames[rowProject] = projectName;
                    }
                }
            }

            visible.Add(new AgentWorkflowUsageHttpDto(
                row.WorkflowId, row.WorkflowName, row.ProjectId, row.WorkflowVersionId, row.WorkflowVersionNumber,
                row.WorkflowVersionStatus, row.AgentVersionId, numbers[row.AgentVersionId], projectName));
        }

        return Ok(new AgentUsageHttpResponse(agentId, visible, found.Truncated));
    });

    /// <summary>Gets one agent version (any status; a caller that runs it must require Published).</summary>
    /// <param name="agentVersionId">The agent version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("versions/{agentVersionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetVersion(Guid agentVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = await _reader.GetVersionAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false);
        // A version that declares capabilities is read only by a caller who can reach the agent's project; otherwise the same 404 as a missing version.
        if (version is null || ((version.Capabilities is { Count: > 0 } || version.DelegateVersionIds is { Count: > 0 }) && !await _projectAccess.CanAccessAsync(version.ProjectId, cancellationToken).ConfigureAwait(false)))
        {
            return NotFoundProblem();
        }

        SetVersionETag(version.RowVersion);
        return Ok(version);
    });

    /// <summary>Creates an agent owned by the caller.</summary>
    /// <param name="request">The agent's project, name and description.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.AgentCreated)]
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Create([FromBody] CreateAgentHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var agentId = await _writer.CreateAgentAsync(
            new CreateAgentRequest(request.ProjectId, request.Name ?? string.Empty, request.Description), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/agents/{agentId}", new { agentId });
    });

    /// <summary>Saves the agent's draft: edits the current draft, or creates the next version when there is none.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="request">The draft content.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.AgentDraftSaved)]
    [HttpPut("{agentId:guid}/draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> SaveDraft(Guid agentId, [FromBody] SaveAgentDraftHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var declarations = (request.Capabilities ?? Array.Empty<CapabilityDeclarationHttpDto>())
            .Select(c => c is null
                ? new CapabilityDeclaration(string.Empty, null, Array.Empty<string>())
                : new CapabilityDeclaration(c.CapabilityKey ?? string.Empty, c.ConnectionId, c.AllowedOperations ?? Array.Empty<string>(), c.SecureTextAssetName))
            .ToArray();
        // Saving a draft needs the agent's project, like renaming does, whether or not it declares capabilities (a save with none replaces, and so clears, earlier declarations):
        // a missing agent, another tenant's and one in a project the caller cannot reach are the same 404.
        var existing = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
        if (existing is null || !await _projectAccess.CanAccessAsync(existing.Agent.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        var facts = HttpContext.AuditFacts().Set("capabilityCount", declarations.Length)
            .Set("capabilitiesNeedChecker", await _capabilities.RequiresCheckerAsync(declarations, cancellationToken).ConfigureAwait(false));
        if (request.DelegateVersionIds is { } pins)
        {
            facts.Set("delegateCount", pins.Distinct().Count());
        }

        var agentVersionId = await _writer.SaveDraftVersionAsync(
            agentId,
            new AgentDraft(
                request.SystemInstructions ?? string.Empty, request.ModelAlias, request.MaxIterations, request.MaxContextTokens,
                request.ToolVersionIds ?? Array.Empty<Guid>(),
                request.MaxToolCallsPerResponse, request.MaxToolCallsPerNode,
                request.InputSchemaJson, request.OutputSchemaJson, request.ToolResultWindow,
                declarations, request.Kind, request.DelegateVersionIds),
            cancellationToken).ConfigureAwait(false);
        return Ok(new { agentVersionId });
    });

    /// <summary>Lists the agent kinds (ref.AgentKinds): reference data for the kind chip on each agent row and each pinned delegate, and for the kind picker.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="AgentKindsHttpResponse"/> in display order; reference data only, no tenant data.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.view; user principals only (the class-level caller rule).
    /// 2. Read every row of ref.AgentKinds (a failed read is a 500, never a partial list).
    /// 3. Map each row to code, short label, label, description, availability and sort order.
    /// </remarks>
    [HttpGet("kinds")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> ListKinds(CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var rows = await _kinds.ListAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new AgentKindsHttpResponse(rows.Select(k => new AgentKindHttpItem(k.KindCode, k.ShortLabel, k.Label, k.Description, k.IsAvailable, k.SortOrder)).ToList()));
    });

    /// <summary>Lists the agents an agent may call ("agents this agent may call" picker): published, schema-complete versions, each flagged callable or refused with the reason.</summary>
    /// <param name="forAgentId">The agent being edited (optional): its project decides which agents are reachable and its own versions are refused as a self-pin. Without it only tenant-wide agents are listed.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="CallableAgentsHttpResponse"/>; 404 for a missing agent, another tenant's, or one in a project the caller cannot reach.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.view.
    /// 2. With forAgentId: read the agent in the caller's tenant; missing or in an unreachable project is the same 404; its project scopes the list.
    /// 3. Ask the delegate catalog (tenant from the validated claims) for the callable and refused entries.
    /// </remarks>
    [HttpGet("callable")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> ListCallable([FromQuery] Guid? forAgentId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        Guid? projectId = null;
        if (forAgentId is { } agentId)
        {
            var existing = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
            if (existing is null || !await _projectAccess.CanAccessAsync(existing.Agent.ProjectId, cancellationToken).ConfigureAwait(false))
            {
                return NotFoundProblem();
            }

            projectId = existing.Agent.ProjectId;
        }

        var agents = await _delegateCatalog.ListCallableAsync(_tenant.Current.Value, forAgentId, projectId, cancellationToken).ConfigureAwait(false);
        return Ok(new CallableAgentsHttpResponse(agents));
    });

    /// <summary>Shows the agents a version pins as delegates, with each callee's contract fields (name, version, kind, description, input and output schema) and whether it is still callable.</summary>
    /// <param name="agentVersionId">The caller's version (any status).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="AgentDelegatesHttpResponse"/>; 404 for a missing version, another tenant's, or one in a project the caller cannot reach.</returns>
    [HttpGet("versions/{agentVersionId:guid}/delegates")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetDelegates(Guid agentVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = await _reader.GetVersionAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || !await _projectAccess.CanAccessAsync(version.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        return Ok(new AgentDelegatesHttpResponse(agentVersionId, await _delegateCatalog.GetDelegatesAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false)));
    });

    /// <summary>Pins a published agent version as a delegate of a DRAFT version (idempotent). Refusals carry a stable code: DELEGATE_NOT_FOUND, DELEGATE_NOT_PUBLISHED, DELEGATE_OTHER_PROJECT, DELEGATE_NO_SCHEMA,
    /// DELEGATE_SELF_PIN, DELEGATE_NOT_READ_ONLY, DELEGATION_CYCLE, DELEGATION_DEPTH (400); a published version is DELEGATES_FROZEN (409).</summary>
    /// <param name="agentVersionId">The draft version.</param>
    /// <param name="delegateVersionId">The published callee version.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="AgentDelegatesHttpResponse"/> with the pins after the change; 404 for a missing version or one in a project the caller cannot reach.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.manage (the writer re-checks it).
    /// 2. Read the version in the caller's tenant; missing or in an unreachable project is the same 404.
    /// 3. The writer judges the pin and every other pin of the draft, then the store pins it under the agent lock.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.AgentDelegateAdded)]
    [HttpPut("versions/{agentVersionId:guid}/delegates/{delegateVersionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> AddDelegate(Guid agentVersionId, Guid delegateVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = await _reader.GetVersionAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || !await _projectAccess.CanAccessAsync(version.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        var pins = await _delegateWriter.AddDelegateAsync(agentVersionId, delegateVersionId, cancellationToken).ConfigureAwait(false);
        return Ok(new AgentDelegatesHttpResponse(agentVersionId, pins));
    });

    /// <summary>Removes a delegate pin from a DRAFT version (idempotent).</summary>
    /// <param name="agentVersionId">The draft version.</param>
    /// <param name="delegateVersionId">The callee version to unpin.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 404 for a missing version or one in a project the caller cannot reach; 409 DELEGATES_FROZEN for a published version.</returns>
    [Audited(GatewayAuditEventTypes.AgentDelegateRemoved)]
    [HttpDelete("versions/{agentVersionId:guid}/delegates/{delegateVersionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> RemoveDelegate(Guid agentVersionId, Guid delegateVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = await _reader.GetVersionAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || !await _projectAccess.CanAccessAsync(version.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        await _delegateWriter.RemoveDelegateAsync(agentVersionId, delegateVersionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Publishes a draft version. The author cannot publish a version whose tools write or need a credential scope,
    /// and nobody can publish one that pins a tool version they authored that writes or needs a credential scope.</summary>
    /// <remarks>Requires an If-Match header with the version's ETag: missing is 428, malformed 400, stale 409 (nothing changes).
    /// Answers 204 when published with nothing to flag, or 200 with <c>{ "warnings": [ { "code", "message" } ] }</c> when published with a non-blocking
    /// warning (READ_AND_WRITE_TOOLS_COMBINED: a definition-backed tool is pinned together with a Write tool; S4 / C45).</remarks>
    /// <param name="agentVersionId">The draft version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.AgentPublished)]
    [HttpPost("versions/{agentVersionId:guid}/publish")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishAgent)]
    public Task<IActionResult> Publish(Guid agentVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        // A version that declares capabilities names connections, so publishing it needs the agent's project, like reading it does: otherwise the same 404 as a missing version.
        var declared = await _reader.GetVersionAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (declared is { Capabilities.Count: > 0 } && !await _projectAccess.CanAccessAsync(declared.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        var result = await _writer.PublishVersionAsync(agentVersionId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return result.Warnings.Count == 0 ? NoContent() : Ok(new { warnings = result.Warnings.Select(w => new { code = w.Code, message = w.Message }) });
    });

    /// <summary>Reads the tenant's tool-call maximum (the platform default when the tenant never set one).</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="AgentToolCallSettings"/>; 403 when the caller is not a tenant administrator.</returns>
    [HttpGet("settings")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> GetSettings(CancellationToken cancellationToken) => AdminOnlyAsync(async () =>
        Ok(await _settings.GetAsync(_tenant.Current.Value, cancellationToken).ConfigureAwait(false)));

    /// <summary>Sets the tenant's tool-call maximum. Lowering it never edits an existing version; runs are held to the lower value.</summary>
    /// <param name="request">The two maximums.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the stored settings; 400 when a value is out of range; 403 for a non-administrator.</returns>
    [Audited(GatewayAuditEventTypes.AgentSettingsUpdated)]
    [HttpPut("settings")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> PutSettings([FromBody] AgentSettingsHttpBody request, CancellationToken cancellationToken) => AdminOnlyAsync(async () =>
        Ok(await _settings.SetAsync(
            _tenant.Current.Value, request.MaxToolCallsPerResponse, request.MaxToolCallsPerNode, CallerUserId(), cancellationToken, request.ToolResultWindow).ConfigureAwait(false)));

    /// <summary>Sets the tenant's delegation depth limit (levels of called agents below the workflow step's agent): 1 to 3, never more than the hard maximum 3.</summary>
    /// <param name="request">The new limit.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the stored settings (as GET settings, including maxDelegationDepth); 400 with code DELEGATION_DEPTH_SETTING_INVALID for 0, a negative value or 4 and above; 403 for a non-administrator.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.manage and the caller must be a tenant administrator (the same rule as the tool-call maximum).
    /// 2. The service validates 1 to 3 and updates only the depth column; the actor comes from the validated token.
    /// 3. Audited as catalog.agent.settings-updated (granted, or denied with the code).
    /// </remarks>
    [Audited(GatewayAuditEventTypes.AgentSettingsUpdated)]
    [HttpPut("settings/delegation")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> PutDelegationSettings([FromBody] AgentDelegationSettingsHttpBody request, CancellationToken cancellationToken) => AdminOnlyAsync(async () =>
        Ok(await _delegationSettings.SetMaxDelegationDepthAsync(_tenant.Current.Value, request.MaxDelegationDepth, CallerUserId(), cancellationToken).ConfigureAwait(false)),
        "Only a tenant administrator can change this setting.");

    /// <summary>Archives an agent (idempotent). Its published versions stay readable by id.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.AgentArchived)]
    [HttpPost("{agentId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Archive(Guid agentId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.ArchiveAgentAsync(agentId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Renames an agent and/or edits its description. The agent id, project, owner and versions never change.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="request">The new name and/or description; an omitted (null) field keeps the stored value, an empty description clears it.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the updated agent detail (as GET returns it); 400 for a blank or over-long name or over-long description;
    /// 404 for a missing agent, another tenant's, or one in a project the caller cannot reach; 409 for an archived agent.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.manage (the same permission as saving a draft).
    /// 2. Read the agent in the caller's tenant; missing, or in a project the caller cannot reach, is the same 404.
    /// 3. The writer validates, then the store updates under a row lock (archived is 409; an unchanged update succeeds without writing).
    /// 4. Read the agent again and return it with the project name masked as in GET.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.AgentUpdated)]
    [HttpPatch("{agentId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Update(Guid agentId, [FromBody] UpdateAgentHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var existing = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
        if (existing is null || !await _projectAccess.CanAccessAsync(existing.Agent.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        await _writer.UpdateAgentAsync(agentId, request.Name, request.Description, cancellationToken).ConfigureAwait(false);
        var detail = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
        return detail is null ? NotFoundProblem() : Ok(detail with { Agent = await MaskProjectNameAsync(detail.Agent, cancellationToken).ConfigureAwait(false) });
    });

    /// <summary>Runs an action only for a tenant administrator and maps the catalog's exceptions.</summary>
    /// <param name="action">The action body.</param>
    /// <returns>403 for a non-administrator; otherwise the action's result.</returns>
    private async Task<IActionResult> AdminOnlyAsync(Func<Task<IActionResult>> action, string deniedTitle = "The tool-call maximum is a tenant-wide setting and needs a tenant administrator.")
    {
        if (!await _access.IsTenantAdministratorAsync(_tenant.Current.Value, CallerUserId(), HttpContext.RequestAborted).ConfigureAwait(false))
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: deniedTitle);
        }

        return await RunAsync(action).ConfigureAwait(false);
    }

    /// <summary>The caller from the validated "sub" claim, never from the request body.</summary>
    /// <returns>The caller's user id.</returns>
    /// <exception cref="InvalidOperationException">The authenticated request has no valid sub claim.</exception>
    private Guid CallerUserId()
    {
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(sub, out var userId) && userId != Guid.Empty
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
