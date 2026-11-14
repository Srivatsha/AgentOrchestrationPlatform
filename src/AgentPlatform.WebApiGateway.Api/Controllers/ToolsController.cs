// File: ToolsController.cs
// HTTP entry point for reusable Tool definitions (spec section 21). No business logic here; see
// AgentsController for the shared shape. Permissions: reads need agents.view (the Library shows tools
// to everyone who sees agents); create and save draft need tools.manage; publish needs tools.publish
// and an If-Match header with the version's ETag; each is re-checked by the writer. A tool version in a response holds a credential target type and scope NAME only: no secret
// is ever stored, so none can be returned. A missing tool and another tenant's tool return the same 404.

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

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Catalog reads.</param>
    /// <param name="writer">Catalog writes.</param>
    /// <param name="projects">Tenant-scoped project existence, for the list filter.</param>
    /// <param name="tenant">The ambient tenant, populated from validated claims.</param>
    public ToolsController(IToolCatalogReader reader, IToolCatalogWriter writer, IProjectValidator projects, ITenantContextAccessor tenant)
    {
        _reader = reader;
        _writer = writer;
        _projects = projects;
        _tenant = tenant;
    }

    /// <summary>Lists the tenant's non-archived tools, optionally those of one project plus tenant-wide ones.</summary>
    /// <param name="projectId">Optional project filter; an unknown or foreign project is 404.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List([FromQuery] Guid? projectId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (projectId is { } id && !await _projects.ProjectExistsAsync(id).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        return Ok(await _reader.ListAsync(_tenant.Current.Value, projectId, cancellationToken).ConfigureAwait(false));
    });

    /// <summary>Gets one tool with all of its versions.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{toolId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid toolId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var detail = await _reader.GetToolAsync(_tenant.Current.Value, toolId, cancellationToken).ConfigureAwait(false);
        return detail is null ? NotFoundProblem() : Ok(detail);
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
    [HttpPut("{toolId:guid}/draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageTool)]
    public Task<IActionResult> SaveDraft(Guid toolId, [FromBody] SaveToolDraftHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (!Enum.TryParse<ToolSideEffect>(request.SideEffect, ignoreCase: true, out var sideEffect)
            || !Enum.IsDefined(sideEffect))
        {
            throw new AgentCatalogValidationException("SideEffect must be 'ReadOnly' or 'Write'.");
        }

        var toolVersionId = await _writer.SaveDraftVersionAsync(
            toolId,
            new ToolDraft(
                request.ConnectorType ?? string.Empty, request.OperationConfigJson ?? string.Empty, request.InputSchemaJson ?? string.Empty,
                sideEffect, request.CredentialTargetType, request.CredentialScopeName),
            cancellationToken).ConfigureAwait(false);
        return Ok(new { toolVersionId });
    });

    /// <summary>Archives a tool (idempotent). It disappears from lists and cannot be added to an agent; an agent version that already
    /// pins one of its versions is refused at publish, at promotion and at run time. Nothing is deleted.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 404 for a missing or other-tenant tool; 403 without tools.manage.</returns>
    [HttpPost("{toolId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageTool)]
    public Task<IActionResult> Archive(Guid toolId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.ArchiveToolAsync(toolId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Publishes a draft tool version. Its content, name and description are immutable from then on. The author
    /// cannot publish a version that writes or has a credential scope.</summary>
    /// <remarks>Requires an If-Match header with the version's ETag: missing is 428, malformed 400, stale 409 (nothing changes).</remarks>
    /// <param name="toolVersionId">The draft version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost("versions/{toolVersionId:guid}/publish")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishTool)]
    public Task<IActionResult> Publish(Guid toolVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.PublishVersionAsync(toolVersionId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });
}
