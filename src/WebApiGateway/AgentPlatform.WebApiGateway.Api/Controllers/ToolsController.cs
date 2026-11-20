// File: ToolsController.cs
// HTTP entry point for reusable Tool definitions (spec section 21). No business logic here; see
// AgentsController for the shared shape. Permissions: reads need agents.view (the Library shows tools
// to everyone who sees agents); create and save draft need tools.manage; publish needs tools.publish
// and an If-Match header with the version's ETag; archive and unarchive need tools.archive (Admin only, migration 0042);
// GET ?includeArchived=true needs tools.archive too (403 otherwise); GET {toolId}/usage needs agents.view; each is re-checked by the writer or guard. A tool version in a response holds a credential target type and scope NAME only: no secret
// is ever stored, so none can be returned. A missing tool and another tenant's tool return the same 404.
// The draft body takes an optional connectorOperationKey (build-connector-operations-catalog): an unknown key is 400, and a Planned
// operation is 400 with the problem member code = OPERATION_NOT_AVAILABLE, at draft save and at publish. A version read shows the key,
// effectiveOperationKey (null key means the connector default, request for HttpApi) and operationStatus (Available or Planned).
// List and read withhold the project NAME of a tool whose project the caller cannot reach (security review, build-library-console).
// Browser secure text (build-destination-simplification deliverable 4): fixedParameters.secureTextRef = { credentialAsset, field } names a Credential asset looked up in the tool's
// project or the shared assets; saving or publishing such a tool needs access to the tool's project (IProjectAccessPolicy through CallerProjectAccess), else the same 404.
// Codes (400, problem member code): SECURE_TEXT_ASSET_REQUIRED (the retired credentialScope shape), SECURE_TEXT_ASSET_NOT_FOUND, SECURE_TEXT_SCOPE_MISMATCH.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Tools and their versions: list, read, create, draft, publish.</summary>
[ApiController]
[Route("api/v1/tools")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ToolsController : CatalogControllerBase
{
    private readonly IToolCatalogReader _reader;
    private readonly IToolCatalogWriter _writer;
    private readonly IProjectValidator _projects;
    private readonly ITenantContextAccessor _tenant;
    private readonly AgentPlatform.AgentCatalog.Application.Services.CatalogCallerGuard _guard;
    private readonly CallerProjectAccess _projectAccess;

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Catalog reads.</param>
    /// <param name="writer">Catalog writes.</param>
    /// <param name="projects">Tenant-scoped project existence, for the list filter.</param>
    /// <param name="tenant">The ambient tenant, populated from validated claims.</param>
    /// <param name="guard">The catalog's permission guard, used to require tools.archive before archived tools are listed.</param>
    /// <param name="projectAccess">The caller's project access, used to withhold the names of projects the caller cannot reach.</param>
    public ToolsController(
        IToolCatalogReader reader, IToolCatalogWriter writer, IProjectValidator projects, ITenantContextAccessor tenant,
        AgentPlatform.AgentCatalog.Application.Services.CatalogCallerGuard guard, CallerProjectAccess projectAccess)
    {
        _guard = guard;
        _projectAccess = projectAccess;
        _reader = reader;
        _writer = writer;
        _projects = projects;
        _tenant = tenant;
    }

    /// <summary>Lists the tenant's non-archived tools, optionally those of one project plus tenant-wide ones.</summary>
    /// <param name="projectId">Optional project filter; an unknown or foreign project is 404.</param>
    /// <param name="includeArchived">True to also list archived tools (each carries archivedAt and isArchived). Only a caller holding
    /// tools.archive (Admin only) may ask; anyone else gets 403 rather than a silently shorter list.</param>
    /// <param name="page">1-based page (default 1).</param>
    /// <param name="pageSize">Rows per page, 1 to 100 (default 25).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with <c>{ items, totalCount, page, pageSize }</c>, ordered by name then id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. When includeArchived is true, require tools.archive through the catalog guard (403 otherwise, logged).
    /// 2. An unknown or foreign project filter is 404.
    /// 3. List the caller's tenant's tools, with archived ones only when allowed and asked for, then cut the page.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List([FromQuery] Guid? projectId, [FromQuery] bool includeArchived, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (includeArchived)
        {
            await _guard.RequireAsync(AgentPlatform.AgentCatalog.Application.Services.CatalogCallerGuard.ToolsArchive).ConfigureAwait(false);
        }

        if (projectId is { } id && !await _projects.ProjectExistsAsync(id).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        // The page is cut in the data query (count + OFFSET/FETCH); only that page's project names are masked.
        var (number, size) = AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.Normalize(page, pageSize);
        var result = await _reader.ListPageAsync(_tenant.Current.Value, projectId, includeArchived, number, size, cancellationToken).ConfigureAwait(false);
        var shown = new List<ToolSummary>(result.Items.Count);
        foreach (var tool in result.Items)
        {
            shown.Add(await MaskProjectNameAsync(tool, cancellationToken).ConfigureAwait(false));
        }

        return Ok(AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.From(shown, result.TotalCount, number, size));
    });

    /// <summary>Hides the project NAME of a tool whose project the caller cannot reach (security review, build-library-console).</summary>
    /// <param name="tool">The tool summary.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The summary unchanged when the caller may reach its project (or it has none); otherwise with ProjectName null.</returns>
    /// <remarks>Tools are tenant-scoped reads, so the row and its project id stay visible as before; only the name, which the
    /// projects list itself never shows to a non-member, is withheld.</remarks>
    private async Task<ToolSummary> MaskProjectNameAsync(ToolSummary tool, CancellationToken cancellationToken) =>
        tool.ProjectName is null || await _projectAccess.CanAccessAsync(tool.ProjectId, cancellationToken).ConfigureAwait(false)
            ? tool
            : tool with { ProjectName = null };

    /// <summary>Lists the agent versions that pin any version of the tool ("where used"). Read-only.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="ToolUsageHttpResponse"/>; 404 for a missing or other-tenant tool.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the tool in the caller's tenant (missing or foreign is the same 404; an archived tool is still readable by id).
    /// 2. Ask the reader for the tenant's agent versions that pin any of its versions.
    /// Agents are not project-gated yet (build-agent-sharing), so the list is tenant-scoped, like GET /api/v1/agents.
    /// </remarks>
    [HttpGet("{toolId:guid}/usage")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetUsage(Guid toolId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var detail = await _reader.GetToolAsync(_tenant.Current.Value, toolId, cancellationToken).ConfigureAwait(false);
        if (detail is null)
        {
            return NotFoundProblem();
        }

        var rows = await _reader.FindAgentVersionsPinningToolAsync(_tenant.Current.Value, toolId, cancellationToken).ConfigureAwait(false);
        return Ok(new ToolUsageHttpResponse(toolId, rows));
    });

    /// <summary>Gets one tool with all of its versions.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{toolId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid toolId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var detail = await _reader.GetToolAsync(_tenant.Current.Value, toolId, cancellationToken).ConfigureAwait(false);
        return detail is null ? NotFoundProblem() : Ok(detail with { Tool = await MaskProjectNameAsync(detail.Tool, cancellationToken).ConfigureAwait(false) });
    });

    /// <summary>Gets one tool version (any status) with its ETag, the token a publish must send as If-Match.</summary>
    /// <param name="toolVersionId">The tool version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("versions/{toolVersionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetVersion(Guid toolVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var versions = await _reader.GetVersionsAsync(_tenant.Current.Value, new[] { toolVersionId }, cancellationToken).ConfigureAwait(false);
        if (versions.Count == 0)
        {
            return NotFoundProblem();
        }

        SetVersionETag(versions[0].RowVersion);
        return Ok(versions[0]);
    });

    /// <summary>Creates a tool. A name already used in the tenant is 409.</summary>
    /// <param name="request">The tool's project, name and description.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ToolCreated)]
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageTool)]
    public Task<IActionResult> Create([FromBody] CreateToolHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var toolId = await _writer.CreateToolAsync(
            new CreateToolRequest(request.ProjectId, request.Name ?? string.Empty, request.Description ?? string.Empty), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/tools/{toolId}", new { toolId });
    });

    /// <summary>Saves the tool's draft: edits the current draft, or creates the next version when there is none.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="request">The draft content.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ToolDraftSaved)]
    [HttpPut("{toolId:guid}/draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageTool)]
    public Task<IActionResult> SaveDraft(Guid toolId, [FromBody] SaveToolDraftHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (!Enum.TryParse<ToolSideEffect>(request.SideEffect, ignoreCase: true, out var sideEffect)
            || !Enum.IsDefined(sideEffect))
        {
            throw new AgentCatalogValidationException("SideEffect must be 'ReadOnly' or 'Write'.");
        }

        if (request.FixedParameters is { ValueKind: System.Text.Json.JsonValueKind.Object } fixedValues && HasSecureTextRef(fixedValues.GetRawText()))
        {
            // Deliverable 4 (Credential asset): the asset is looked up in the tool's project, so the caller must reach that project (IProjectAccessPolicy); otherwise the same 404.
            var detail = await _reader.GetToolAsync(_tenant.Current.Value, toolId, cancellationToken).ConfigureAwait(false);
            if (detail is null || !await _projectAccess.CanAccessAsync(detail.Tool.ProjectId, cancellationToken).ConfigureAwait(false))
            {
                return NotFoundProblem();
            }
        }

        var toolVersionId = await _writer.SaveDraftVersionAsync(
            toolId,
            new ToolDraft(
                request.ConnectorType ?? string.Empty, request.OperationConfigJson ?? string.Empty, request.InputSchemaJson ?? string.Empty,
                sideEffect, request.CredentialTargetType, request.CredentialScopeName, request.ConnectorOperationKey,
                BuildPin(request)),
            cancellationToken).ConfigureAwait(false);
        return Ok(new { toolVersionId });
    });

    /// <summary>Builds the definition pin from the optional request fields: all of the three ids together, or none.</summary>
    /// <param name="request">The save request.</param>
    /// <returns>The pin, or null for a legacy tool.</returns>
    /// <exception cref="AgentCatalogValidationException">When only some of the three pin fields are set.</exception>
    private static DefinitionPin? BuildPin(SaveToolDraftHttpRequest request)
    {
        var any = request.ConnectorDefinitionVersionId is not null || request.ConnectionId is not null || request.DefinitionOperationKey is not null || request.MaxRecordsPerCall is not null || request.FixedParameters is not null;
        if (!any)
        {
            return null;
        }

        if (request.ConnectorDefinitionVersionId is not { } versionId || request.ConnectionId is not { } connectionId || string.IsNullOrWhiteSpace(request.DefinitionOperationKey))
        {
            throw new AgentCatalogValidationException("A definition-backed tool needs connectorDefinitionVersionId, connectionId and definitionOperationKey together.");
        }

        string? fixedJson = null;
        if (request.FixedParameters is { } fixedParameters && fixedParameters.ValueKind != System.Text.Json.JsonValueKind.Null)
        {
            if (fixedParameters.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                throw new AgentCatalogValidationException("FIXED_PARAMETERS_INVALID", "fixedParameters must be a JSON object.");
            }

            fixedJson = fixedParameters.EnumerateObject().Any() ? fixedParameters.GetRawText() : null;
        }

        return new DefinitionPin(versionId, connectionId, request.DefinitionOperationKey, request.MaxRecordsPerCall, fixedJson);
    }

    /// <summary>Archives a tool (idempotent). It disappears from lists and cannot be added to an agent; an agent version that already
    /// pins one of its versions is refused at publish, at promotion and at run time. Nothing is deleted.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 404 for a missing or other-tenant tool; 403 without tools.archive (only Admin holds it).</returns>
    [Audited(GatewayAuditEventTypes.ToolArchived)]
    [HttpPost("{toolId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanArchiveTool)]
    public Task<IActionResult> Archive(Guid toolId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.ArchiveToolAsync(toolId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Restores an archived tool (idempotent). Agents pinning it can be published, promoted and run again.
    /// Only ArchivedAt is cleared; nothing else changes.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 404 for a missing or other-tenant tool; 403 without tools.archive.</returns>
    [Audited(GatewayAuditEventTypes.ToolUnarchived)]
    [HttpPost("{toolId:guid}/unarchive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanArchiveTool)]
    public Task<IActionResult> Unarchive(Guid toolId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.UnarchiveToolAsync(toolId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Publishes a draft tool version. Its content, name and description are immutable from then on. The author
    /// cannot publish a version that writes or has a credential scope.</summary>
    /// <remarks>Requires an If-Match header with the version's ETag: missing is 428, malformed 400, stale 409 (nothing changes).</remarks>
    /// <param name="toolVersionId">The draft version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ToolPublished)]
    [HttpPost("versions/{toolVersionId:guid}/publish")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishTool)]
    public Task<IActionResult> Publish(Guid toolVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = (await _reader.GetVersionsAsync(_tenant.Current.Value, new[] { toolVersionId }, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (version is not null && HasSecureTextRef(version.FixedParametersJson) && !await _projectAccess.CanAccessAsync(version.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem(); // deliverable 4: a secure text tool of a project the caller cannot reach is the same 404 as a missing one
        }

        await _writer.PublishVersionAsync(toolVersionId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Tells whether fixed parameters carry a secure text reference (a Credential asset, or the retired scope shape).</summary>
    /// <param name="fixedParametersJson">The fixed values text, or null.</param>
    /// <returns>True when the text is a JSON object with a secureTextRef member; false otherwise (including text that does not parse, which the writer refuses on its own).</returns>
    private static bool HasSecureTextRef(string? fixedParametersJson)
    {
        if (string.IsNullOrEmpty(fixedParametersJson))
        {
            return false;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(fixedParametersJson, new System.Text.Json.JsonDocumentOptions { MaxDepth = 8 });
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty(AgentPlatform.AgentCatalog.Domain.Rules.BrowserToolRules.SecureTextRefName, out _);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
