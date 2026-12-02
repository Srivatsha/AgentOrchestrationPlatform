// File: ConnectionWizardController.cs
// HTTP entry points of the connection wizard's authoring side (build-connection-wizard part A2). No business logic here: every action calls an application service
// (IConnectionWizardService, IConnectionApprovalService, IConnectionDraftToolService) and CatalogControllerBase turns its exceptions into status codes. Routes:
//   GET   api/v1/connection-types                                   the cards of the Type step: key, name, group, icon key, available or comingSoon, form schema, test, discover (agents.view)
//   POST  api/v1/connections/wizard                                 create: owned definition + Draft version + connection + Draft revision in ONE transaction (connectors.manage), 201
//   PUT   api/v1/connections/{connectionId}/wizard                  update the same (connectors.manage); 409 DEFINITION_NOT_OWNED for a legacy shared definition
//   POST  api/v1/connections/{connectionId}/submit                  submit for the ONE approval (connectors.manage), 201 with the submission
//   GET   api/v1/connections/{connectionId}/submission              the newest submission's review view (agents.view), 404 when none
//   GET   api/v1/connections/submissions/{submissionId}             the review view: generated definition diff, revision diff, credential line, contributors, hashes; ETag = revision token
//   POST  api/v1/connections/submissions/{submissionId}/approve     approve (connectors.publish) with If-Match and the echoed hashes; 403 MAKER_CHECKER, 409 SUBMISSION_STALE
//   POST  api/v1/connections/submissions/{submissionId}/withdraw    withdraw a Pending submission (connectors.manage)
//   POST  api/v1/connections/{connectionId}/draft-tools             generate draft tools for the chosen operations (tools.manage; project access through IProjectAccessPolicy, same 404)
// Tenant and user come only from the validated token. A missing and a foreign id return the same 404.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Connection types, the wizard save, the one approval and draft tools.</summary>
[ApiController]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectionWizardController : CatalogControllerBase
{
    private readonly IConnectionWizardService _wizard;
    private readonly IConnectionApprovalService _approvals;
    private readonly IConnectionDraftToolService _tools;
    private readonly CallerProjectAccess _projectAccess;

    /// <summary>Creates the controller.</summary>
    /// <param name="wizard">The wizard save and the type list.</param>
    /// <param name="approvals">Submit, approve, withdraw and read.</param>
    /// <param name="tools">Draft tool generation.</param>
    /// <param name="projectAccess">The caller's project access (the one IProjectAccessPolicy seam).</param>
    public ConnectionWizardController(IConnectionWizardService wizard, IConnectionApprovalService approvals, IConnectionDraftToolService tools, CallerProjectAccess projectAccess)
    {
        _wizard = wizard;
        _approvals = approvals;
        _tools = tools;
        _projectAccess = projectAccess;
    }

    /// <summary>Lists the connection types (the wizard's Type cards): available ones with their Details form schema, Test behaviour and Discover options, and "comingSoon" ones.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("api/v1/connection-types")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> ListTypes(CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _wizard.ListTypesAsync(cancellationToken).ConfigureAwait(false)));

    /// <summary>Creates a connection with its owned definition, Draft version and Draft revision in one transaction. Nothing is usable until a second person approves the submission. 201.</summary>
    /// <param name="request">The connection facts and the Discover choices.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionCreated, Variant = "wizard")]
    [HttpPost("api/v1/connections/wizard")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Create([FromBody] SaveWizardConnectionHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var saved = await _wizard.SaveDraftAsync(ToSave(null, request), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/connections/{saved.ConnectionId}", saved);
    });

    /// <summary>Saves the wizard's connection again (Draft revision and owned Draft definition version). A save after a submission supersedes it. 200; 409 DEFINITION_NOT_OWNED for a legacy definition.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The connection facts and the Discover choices.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionUpdated, Variant = "wizard")]
    [HttpPut("api/v1/connections/{connectionId:guid}/wizard")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Update(Guid connectionId, [FromBody] SaveWizardConnectionHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _wizard.SaveDraftAsync(ToSave(connectionId, request), cancellationToken).ConfigureAwait(false)));

    /// <summary>
    /// Submits the connection's Draft for the one approval: records the hashes of the manifest and the revision. 201.
    /// build-simple-approvals: the optional body <c>{ link: { projectId, credentialAssetId, dataScope, operations } }</c> asks for the connection's first project link in the same step (a Pending link
    /// revision tied to the submission; one Approve activates both). The caller must be a project admin of the project (404 or 403 PROJECT_ADMIN_REQUIRED, as for a link request).
    /// </summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The optional first project link; the body may be omitted.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.connection.submitted")]
    [HttpPost("api/v1/connections/{connectionId:guid}/submit")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Submit(Guid connectionId, [FromBody] SubmitConnectionHttpRequest? request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        try
        {
            var link = request?.Link is { } l ? new SubmissionLinkRequest(l.ProjectId ?? Guid.Empty, l.CredentialAssetId, l.DataScope, l.Operations) : null;
            var submission = await _approvals.SubmitAsync(connectionId, cancellationToken, link).ConfigureAwait(false);
            return Created($"/api/v1/connections/submissions/{submission.SubmissionId}", submission);
        }
        catch (AgentPlatform.AgentCatalog.Domain.Exceptions.ProjectConnectionLinkException ex)
        {
            // The link's own coded refusal (PROJECT_ADMIN_REQUIRED, LOGIN_REQUIRED, LOGIN_KIND_NOT_ACCEPTED, DATA_SCOPE_INVALID, LINK_TARGET_NOT_FOUND ...): a plain detail and the code.
            HttpContext.AuditFacts().Deny(ex.Code);
            var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: ex.Status, title: "The project link could not be requested.", detail: ex.Message);
            problem.Extensions["code"] = ex.Code;
            return new ObjectResult(problem) { StatusCode = ex.Status };
        }
    });

    /// <summary>Reads the connection's newest submission as the review view (any status). 404 when it never had one.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("api/v1/connections/{connectionId:guid}/submission")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetLatest(Guid connectionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var view = await _approvals.GetLatestAsync(connectionId, cancellationToken).ConfigureAwait(false);
        SetVersionETag(view.RevisionRowVersion);
        return Ok(view);
    });

    /// <summary>Reads a submission as the review view and sets the ETag (the token the approval must send as If-Match).</summary>
    /// <param name="submissionId">The submission id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("api/v1/connections/submissions/{submissionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid submissionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var view = await _approvals.GetAsync(submissionId, cancellationToken).ConfigureAwait(false);
        SetVersionETag(view.RevisionRowVersion);
        return Ok(view);
    });

    /// <summary>
    /// Approves a submission: connectors.publish, If-Match (the view's ETag) and the two echoed hashes. The caller must not be the submitter or an author while the tenant requires a second person (403 MAKER_CHECKER);
    /// contributors who did not submit it may approve. Publishes the definition version, activates the revision and approves the tied first project link, if any, in one transaction. 204; 409 SUBMISSION_STALE when what was shown is not what is stored; 428 without If-Match.
    /// </summary>
    /// <param name="submissionId">The submission id.</param>
    /// <param name="request">The echoed hashes.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.connection.approved")]
    [HttpPost("api/v1/connections/submissions/{submissionId:guid}/approve")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> Approve(Guid submissionId, [FromBody] ApproveSubmissionHttpRequest? request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _approvals.ApproveAsync(submissionId, ReadIfMatchToken(), new ApprovalEcho(request?.ManifestSha256, request?.RevisionSha256), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Withdraws a Pending submission (any connectors.manage holder; it only narrows).</summary>
    /// <param name="submissionId">The submission id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.connection.submission-withdrawn")]
    [HttpPost("api/v1/connections/submissions/{submissionId:guid}/withdraw")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Withdraw(Guid submissionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _approvals.WithdrawAsync(submissionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Generates draft tools for the chosen operations of an approved connection. 201 with the tools; 409 CONNECTION_NOT_APPROVED before approval; 404 for a project the caller cannot reach.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The project and operation keys.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <remarks>Steps: a named project must be reachable by the caller through the one project access policy (otherwise the same 404 as a missing project), then the service creates the drafts.</remarks>
    [Audited("connectors.connection.tools-generated")]
    [HttpPost("api/v1/connections/{connectionId:guid}/draft-tools")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageTool)]
    public Task<IActionResult> GenerateTools(Guid connectionId, [FromBody] GenerateDraftToolsHttpRequest? request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (!await _projectAccess.CanAccessAsync(request?.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        var tools = await _tools.GenerateAsync(connectionId, new DraftToolsRequest(request?.ProjectId, request?.OperationKeys), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/connections/{connectionId}", tools);
    });

    /// <summary>Maps the body to the service request (parameters and manifest sent as an object or as text).</summary>
    private static WizardSaveRequest ToSave(Guid? connectionId, SaveWizardConnectionHttpRequest r) => new(
        connectionId, r.TypeKey ?? string.Empty, r.Name ?? string.Empty, r.Description, r.BaseUrl ?? string.Empty, r.CredentialTargetType, r.CredentialScopeName, r.MaxRecordsPerCall,
        Text(r.Parameters), r.Auth is { ValueKind: JsonValueKind.Object } auth ? auth : null,
        r.Operations?.Select(o => new WizardOperation(
            o.Key ?? string.Empty, o.DisplayName ?? string.Empty, o.Category, o.Description, o.Method ?? string.Empty, o.Path ?? string.Empty, o.RecordsPath,
            o.Parameters?.Select(p => new WizardParameter(p.Name ?? string.Empty, p.In ?? string.Empty, p.Type ?? "string", p.Required ?? false)).ToList())).ToList(),
        Text(r.Manifest),
        r.Relational, r.Discovery is { JobId: { } jobId } discovery ? new RelationalDiscoverySelection(jobId, discovery.Keys ?? new List<string>()) : null,
        r.Mailbox, r.Browser);

    /// <summary>Reads a manifest sent as a JSON object or as JSON text; null when none was sent.</summary>
    private static string? Text(JsonElement? element) => element switch
    {
        null => null,
        { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { } value => value.GetRawText(),
    };
}

/// <summary>Wire body of POST api/v1/connections/{connectionId}/submit (optional).</summary>
/// <param name="Link">The first project link to request with the connection, or null.</param>
public sealed record SubmitConnectionHttpRequest(SubmitConnectionLinkHttpRequest? Link);

/// <summary>The first project link a maker asks for while submitting a connection.</summary>
/// <param name="ProjectId">The project to link the connection to (the caller must be a project admin of it).</param>
/// <param name="CredentialAssetId">The login (a Credential asset), or null for a connection that signs in with none.</param>
/// <param name="DataScope">all or selected (default all).</param>
/// <param name="Operations">The operation keys of a selected scope.</param>
public sealed record SubmitConnectionLinkHttpRequest(Guid? ProjectId, Guid? CredentialAssetId, string? DataScope, List<string?>? Operations);
