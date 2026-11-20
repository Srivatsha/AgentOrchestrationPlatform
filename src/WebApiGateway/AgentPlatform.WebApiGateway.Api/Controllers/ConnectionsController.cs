// File: ConnectionsController.cs
// HTTP entry point for tenant-level connections, their revisions and connection tests (build-connector-framework, D4, D11). No business
// logic here: every action calls IConnectionService. A connection PUT changes only the name and description: base URL, parameters, credential
// scope and cap change only through a Draft revision that a DIFFERENT person with connectors.publish activates (If-Match, 403 MAKER_CHECKER for
// the author). Permissions: reads agents.view; create, rename, draft, discard, archive and the test request connectors.manage; activate
// connectors.publish. The test routes only insert and read a row of ids: this host never contacts the data source or the Credential Broker.
// A missing and a foreign id return the same 404.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Connections: list, read, create, rename, draft revisions, activate, discard, archive, test.</summary>
[ApiController]
[Route("api/v1/connections")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectionsController : CatalogControllerBase
{
    private readonly IConnectionService _service;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The connection service.</param>
    public ConnectionsController(IConnectionService service) => _service = service;

    /// <summary>Lists the tenant's connections, optionally of one definition; <c>includeArchived=true</c> also needs connectors.manage.</summary>
    /// <param name="definitionId">Optional definition filter.</param>
    /// <param name="includeArchived">True to include archived connections.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List([FromQuery] Guid? definitionId, [FromQuery] bool includeArchived, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ListAsync(definitionId, includeArchived, cancellationToken).ConfigureAwait(false)));

    /// <summary>Creates a connection with its first Draft revision (not usable by tools until a second person activates it). 201 with connectionId and revisionId.</summary>
    /// <param name="request">The binding and the first revision's content.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionCreated, Variant = "legacy")]
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Create([FromBody] CreateConnectionHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var created = await _service.CreateAsync(
            request.DefinitionId ?? Guid.Empty, request.Name ?? string.Empty, request.Description,
            Content(request.BaseUrl, request.Parameters, request.CredentialTargetType, request.CredentialScopeName, request.MaxRecordsPerCall), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/connections/{created.ConnectionId}", created);
    });

    /// <summary>Reads one connection with all of its revisions (each with its ETag token in rowVersion).</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{connectionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid connectionId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.GetAsync(connectionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Renames a connection (name and description only).</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The new name and description.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionUpdated, Variant = "legacy")]
    [HttpPut("{connectionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Update(Guid connectionId, [FromBody] UpdateConnectionHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.UpdateDetailsAsync(connectionId, request.Name ?? string.Empty, request.Description, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Saves a Draft revision (edits the existing draft, or creates the next revision number). The saver becomes its author.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The revision content.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionDraftSaved, Variant = "legacy")]
    [HttpPut("{connectionId:guid}/draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> SaveDraft(Guid connectionId, [FromBody] SaveConnectionRevisionHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var revisionId = await _service.SaveDraftRevisionAsync(
            connectionId, Content(request.BaseUrl, request.Parameters, request.CredentialTargetType, request.CredentialScopeName, request.MaxRecordsPerCall), cancellationToken).ConfigureAwait(false);
        return Ok(new { revisionId });
    });

    /// <summary>Reads one revision with its ETag (the token an activation must send as If-Match).</summary>
    /// <param name="revisionId">The revision id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("revisions/{revisionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetRevision(Guid revisionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var revision = await _service.GetRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
        SetVersionETag(revision.RowVersion);
        return Ok(revision);
    });

    /// <summary>Activates a Draft revision (maker-checker): connectors.publish, If-Match, never the author (403 MAKER_CHECKER). The previous Active revision becomes Superseded.</summary>
    /// <param name="revisionId">The draft revision id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionRevisionActivated)]
    [HttpPost("revisions/{revisionId:guid}/activate")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> Activate(Guid revisionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.ActivateRevisionAsync(revisionId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Discards the connection's Draft revision. 404 when there is none.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionDraftDiscarded)]
    [HttpPost("{connectionId:guid}/discard-draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> DiscardDraft(Guid connectionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.DiscardDraftAsync(connectionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Kill switch: archives the connection (idempotent, single person); every later call through it is refused.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionArchived)]
    [HttpPost("{connectionId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Archive(Guid connectionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.ArchiveAsync(connectionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>
    /// Requests a reachability test or a credentialed test request (GET or HEAD of a validated path); the Runner claims it. 202 with the Pending test. 409 while a test is open, 429 above
    /// 10 per tenant per minute, 10 per user per 10 minutes or 20 per connection per hour (TEST_RATE_LIMITED). 400 for TEST_METHOD_NOT_ALLOWED, TEST_PATH_INVALID, TEST_KIND_INVALID or SAMPLE_URL_NOT_UNDER_BASE_URL.
    /// Every request and refusal is audited.
    /// </summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">Optionally the revision to test (Draft or Active), the kind, the method and the path.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.test.requested")]
    [HttpPost("{connectionId:guid}/tests")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> RequestTest(Guid connectionId, [FromBody] RequestConnectionTestHttpRequest? request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var test = await _service.RequestConnectionTestAsync(
            connectionId, new ConnectionTestRequest(request?.RevisionId, request?.Kind ?? "reachability", request?.Method, request?.Path, request?.Url), cancellationToken).ConfigureAwait(false);
        return Accepted($"/api/v1/connections/{connectionId}/tests/{test.TestId}", test);
    });

    /// <summary>Reads a test's result: status, a generic result code, the HTTP status seen and the elapsed time. Nothing the probe saw is stored.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="testId">The test id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{connectionId:guid}/tests/{testId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetTest(Guid connectionId, Guid testId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.GetTestAsync(connectionId, testId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Maps the body fields to revision content; parameters sent as an object or as text become JSON text.</summary>
    private static ConnectionRevisionContent Content(string? baseUrl, System.Text.Json.JsonElement? parameters, string? targetType, string? scopeName, int? maxRecords) =>
        new(baseUrl ?? string.Empty,
            parameters is { ValueKind: System.Text.Json.JsonValueKind.String } text ? text.GetString() : parameters is { ValueKind: not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) } element ? element.GetRawText() : null,
            targetType, scopeName, maxRecords);
}
