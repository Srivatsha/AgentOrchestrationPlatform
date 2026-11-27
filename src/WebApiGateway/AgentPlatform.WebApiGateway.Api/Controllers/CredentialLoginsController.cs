// File: CredentialLoginsController.cs
// HTTP entry point of "logins by name" (build-browser-connection-wizard A4; threat note docs/architecture/threat-models/credential-logins.md). The Sign-in step of the Console's Add
// connection wizard and the Credential asset form use these routes:
//   GET  /api/v1/credential-logins/capabilities          { canAdd, reason }: whether this platform has a login store (reason LOGIN_STORE_NOT_CONFIGURED when not).
//   GET  /api/v1/credential-logins?connectionType=       the saved logins (Credential assets) of browser, sql-server or mailbox the caller can reach: [{ assetId, name, projectId,
//                                                        targetType, scopeName, connectionCount, activeConnectionCount }]. Never a value. activeConnectionCount (SE-L01) counts the
//                                                        tenant's connections, archived ones too, with an Active revision on the login: replacing it then needs connectors.publish.
//   POST /api/v1/credential-logins                       { connectionType, connectionName, loginName, username, password } -> 201 { assetId, loginName, targetType, scopeName }. With projectId the
//                                                        body carries connectionId INSTEAD (SE-A05): the connection's name and type are read server-side (tenant-scoped; unknown = the same 404)
//                                                        and any connectionName/connectionType sent is ignored.
//   PUT  /api/v1/credential-logins/{assetId}             { username, password } -> 204: replaces the stored login of a Credential asset whose pair is a scope THIS tenant registered.
//   GET  /api/v1/credential-logins/{assetId}/usage       { name, kindLabel, scope, lastChangedAt, lastChangedByName, connections: [{ connectionId, connectionName, typeKey, projectName, status, via }] }: where the
//                                                        login's PAIR is used (never a value). The asset is resolved first (missing, another tenant's, an unreachable project's and a non-login type are the same 404);
//                                                        then agents.view is required (403), and for a SHARED asset also assets.manage, connectors.manage, connectors.publish or tenant Admin (403); a project asset is
//                                                        for project members and tenant Admins holding agents.view. A link of a project the caller cannot reach shows projectName "Another project" (SE-A07, SE-A08; build-project-connections A6).
// build-project-connections D7: POST also takes an optional projectId (a login for a project: the caller must reach it (404) and administer it (403 PROJECT_ADMIN_REQUIRED); connectors.manage is not
// required, assets.manage still is), PUT needs connectors.manage OR project admin of the project the login was added for, and a login a live link uses needs connectors.publish to replace.
// No business logic here: every action calls CredentialLoginService. Tenant and user come from the validated principal through CatalogCallerGuard (connectors.manage, database
// personas; user principals only: the class declares the user kind, so a service principal is refused). The client never sends a tenant, a user, a scope or a target type.
//
// SECRET HANDLING. The write routes read the request body BY HAND (at most 8 KiB, a JSON object with string members) instead of model binding, so (1) no username or password can
// reach a model-state error, a binder message or the audited pipeline's argument harvest (there is no body parameter), (2) a malformed body gets a fixed 400 that echoes nothing, and
// (3) the values live in one LoginCredentials object that prints a fixed marker and is dropped when the service returns. Every response carries Cache-Control: no-store and
// never contains a username or password. The audited pipeline never reads a request body, and the event type declares no username or password attribute.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Saved logins: list, capabilities, add and replace.</summary>
[ApiController]
[Route("api/v1/credential-logins")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class CredentialLoginsController : CatalogControllerBase
{
    private const string AssetsManage = "assets.manage";

    private readonly CredentialLoginService _service;
    private readonly CatalogCallerGuard _guard;
    private readonly IProjectConnectionLinkService _links;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The login service.</param>
    /// <param name="guard">Resolves the caller (tenant and user from validated claims) and re-checks a permission server-side.</param>
    /// <param name="links">Reads a connection's name and type for a project login (SE-A05).</param>
    public CredentialLoginsController(CredentialLoginService service, CatalogCallerGuard guard, IProjectConnectionLinkService links)
    {
        _service = service;
        _guard = guard;
        _links = links;
    }

    /// <summary>Tells the Console whether a login can be added on this platform.</summary>
    /// <returns>200 { canAdd, reason }.</returns>
    /// <remarks>Steps: no-store; require connectors.manage; answer the service's capabilities (a fixed reason code, never a path or a setting).</remarks>
    [HttpGet("capabilities")]
    public Task<IActionResult> Capabilities() => LoginRunAsync(async () =>
    {
        await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var capabilities = _service.GetCapabilities();
        return Ok(new CredentialLoginCapabilitiesHttpResponse(capabilities.CanAdd, capabilities.Reason));
    });

    /// <summary>Lists the saved logins of one connection type that the caller can reach.</summary>
    /// <param name="connectionType">browser, sql-server or mailbox.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the logins; 400 LOGIN_TYPE_NOT_SUPPORTED for any other type.</returns>
    /// <remarks>Steps: no-store; require connectors.manage; ask the service (tenant-wide assets, plus project assets the caller can reach through IProjectAccessPolicy).</remarks>
    [HttpGet]
    public Task<IActionResult> List([FromQuery] string? connectionType, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var logins = await _service.ListAsync(tenantId, userId, connectionType, cancellationToken).ConfigureAwait(false);
        return Ok(logins.Select(l => new SavedLoginHttpResponse(l.AssetId, l.Name, l.ProjectId, l.TargetType, l.ScopeName, l.ConnectionCount, l.ActiveConnectionCount)).ToList());
    });

    /// <summary>Adds a login: the username and password go once to the vault; the platform derives the scope and the target type.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>201 { assetId, loginName, targetType, scopeName }; 400, 403, 409, 413, 429, 501 or 503 with a fixed code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. no-store; read the body by hand (8 KiB cap, JSON object, string members) so the optional projectId can choose the gate; anything else is a fixed 400 or 413 that echoes nothing.
    ///    With a projectId the connection comes from connectionId (name and type read server-side, SE-A05; 400 LOGIN_INVALID without it, the same 404 when unknown).
    /// 2. Without a projectId: require connectors.manage and assets.manage (the Credential asset is created through the Assets service, so a caller who may not create assets is refused BEFORE a secret is stored).
    ///    With a projectId: require assets.manage; the service checks that the caller reaches (404) and administers (403 PROJECT_ADMIN_REQUIRED) the project, and connectors.manage is not required.
    /// 3. Call the service (it validates, derives, checks the store, rate-limits, writes the REQUIRED Granted audit record, stores the secret and creates the asset) and answer 201 with ids and names only.
    /// </remarks>
    [Audited(CredentialLoginAuditEventTypes.Stored, Required = true)]
    [RequestSizeLimit(CredentialLoginRules.MaxBodyBytes)]
    [HttpPost]
    public Task<IActionResult> Add(CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        using var body = await ReadBodyAsync(cancellationToken).ConfigureAwait(false);
        var hasProject = body is not null && body.Has("projectId");
        var (tenantId, userId) = hasProject ? _guard.Current() : await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        await _guard.RequireAsync(AssetsManage).ConfigureAwait(false);
        if (body is null)
        {
            return BodyProblem();
        }

        Guid? projectId = null;
        if (hasProject)
        {
            projectId = body.GuidOrNull("projectId");
            if (projectId is null)
            {
                throw new CredentialLoginException("LOGIN_INVALID", 400, "The projectId is missing or not acceptable.", "projectId");
            }
        }

        // SE-A05: on the project path the connection is named by id and its name and type are read server-side; connectionName and connectionType from the client are ignored. Unknown = the same 404.
        var connectionType = body.Text("connectionType");
        var connectionName = body.Text("connectionName");
        if (hasProject)
        {
            var connectionId = body.GuidOrNull("connectionId");
            if (connectionId is null)
            {
                throw new CredentialLoginException("LOGIN_INVALID", 400, "The connectionId is missing or not acceptable.", "connectionId");
            }

            var identity = await _links.FindConnectionIdentityAsync(connectionId.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new CredentialLoginException("NOT_FOUND", 404, "The requested item was not found.");
            connectionType = identity.TypeKey;
            connectionName = identity.Name;
        }

        var credentials = new LoginCredentials(body.Text("username"), body.Text("password"));
        var stored = await _service.AddAsync(
            tenantId, userId, connectionType, connectionName, body.Text("loginName"), credentials, projectId, cancellationToken).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status201Created, new StoredLoginHttpResponse(stored.AssetId, stored.LoginName, stored.TargetType, stored.ScopeName));
    });

    /// <summary>Replaces the stored login of a Credential asset (the vault value changes; nothing else does).</summary>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 403 PUBLISH_REQUIRED (an Active connection uses the login and the caller lacks connectors.publish); 404 (the same body for missing, another tenant's, an unreachable project, a platform-list scope and an unsupported type); 400, 413, 429, 501 or 503 with a fixed code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. no-store; read whether the caller holds connectors.manage and connectors.publish (database personas); the service decides (SE-P04: connectors.manage, or project admin of the project the login was added for; SE-L01 / D7: connectors.publish when an Active connection or an approved project link uses the login).
    /// 2. Read the body by hand (as for add); call the service (project reach, tenant-registered scope, publish rule, rate limit, REQUIRED Granted audit record, vault write); answer 204 (403 PUBLISH_REQUIRED when the rule refuses).
    /// </remarks>
    [Audited(CredentialLoginAuditEventTypes.Replaced, Required = true, IdAttribute = "assetId")]
    [RequestSizeLimit(CredentialLoginRules.MaxBodyBytes)]
    [HttpPut("{assetId:guid}")]
    public Task<IActionResult> Replace(Guid assetId, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId) = _guard.Current();
        var canManage = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        using var body = await ReadBodyAsync(cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            // A caller who can neither manage connectors nor (as far as this cheap check knows) administer a project gets the same 403 as before, never a body-shape answer.
            if (!canManage)
            {
                await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
            }

            return BodyProblem();
        }

        var canPublish = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        await _service.ReplaceAsync(tenantId, userId, assetId, new LoginCredentials(body.Text("username"), body.Text("password")), canPublish, canManage, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Reads where a login is used: the connections and project links on its pair. Never a value.</summary>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 { name, kindLabel, scope, lastChangedAt, lastChangedByName, connections }; 403 FORBIDDEN or 404 (the same body for every miss, as the PUT).</returns>
    /// <remarks>Steps: no-store; read which permissions the caller holds (agents.view; assets.manage, connectors.manage, connectors.publish or tenant Admin), from database personas, never the request; the service finds the asset FIRST (a project asset needs reach, a non-login type is refused; any miss is the same 404), then requires agents.view (and, for a shared asset, a managing permission) or answers 403, reads the usage by pair and masks the project name of a link the caller cannot reach.</remarks>
    [HttpGet("{assetId:guid}/usage")]
    public Task<IActionResult> Usage(Guid assetId, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId) = _guard.Current();
        var canViewAgents = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var canSeeSharedUsage = await _guard.HoldsAsync(tenantId, userId, AssetsManage).ConfigureAwait(false)
            || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false)
            || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false)
            || await _guard.IsTenantAdministratorAsync(tenantId, userId).ConfigureAwait(false);
        var usage = await _service.GetUsageAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            name = usage.Name,
            kindLabel = usage.KindLabel,
            scope = usage.Scope,
            lastChangedAt = usage.LastChangedAt,
            lastChangedByName = usage.LastChangedByName,
            connections = usage.Connections.Select(c => new { connectionId = c.ConnectionId, connectionName = c.ConnectionName, typeKey = c.TypeKey, projectName = c.ProjectName, status = c.Status, via = c.Via }).ToList(),
        });
    });

    /// <summary>Marks the response no-store, runs the action and maps the login service's coded refusals.</summary>
    /// <param name="action">The action body.</param>
    /// <returns>The action's result or the mapped problem.</returns>
    private async Task<IActionResult> LoginRunAsync(Func<Task<IActionResult>> action)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        return await RunAsync(async () =>
        {
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (CredentialLoginException ex)
            {
                if (ex.Status == StatusCodes.Status404NotFound)
                {
                    return NotFoundProblem();
                }

                var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: ex.Status, title: ex.Message);
                problem.Extensions["code"] = ex.Code;
                if (ex.Field is not null)
                {
                    problem.Extensions["field"] = ex.Field;
                }

                return new ObjectResult(problem) { StatusCode = ex.Status };
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Reads the request body by hand: at most 8 KiB, a JSON object. Nothing from the body is ever put in a message.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The object, or null when the body is empty, too large, not JSON or not an object.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A declared length over the cap is refused at once; otherwise read at most cap + 1 bytes (a body that fills the extra byte is too large).
    /// 2. Parse as JSON with no comments and no trailing commas; the root must be an object; any failure answers null with no detail (the parser message can quote a character of the text).
    /// </remarks>
    private async Task<LoginBody?> ReadBodyAsync(CancellationToken cancellationToken)
    {
        if (Request.ContentLength is > CredentialLoginRules.MaxBodyBytes)
        {
            return null;
        }

        var buffer = new byte[CredentialLoginRules.MaxBodyBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await Request.Body.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        if (total == 0 || total > CredentialLoginRules.MaxBodyBytes)
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(buffer.AsMemory(0, total), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return new LoginBody(document);
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The fixed 400 for a body that is empty, too large, not JSON or not an object. Echoes nothing.</summary>
    /// <returns>The problem result.</returns>
    private IActionResult BodyProblem()
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status400BadRequest, title: "The request body must be a small JSON object.");
        problem.Extensions["code"] = "LOGIN_INVALID";
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
    }

    /// <summary>A parsed login body; reads string members only.</summary>
    private sealed class LoginBody : IDisposable
    {
        private readonly JsonDocument _document;

        /// <summary>Wraps a parsed document.</summary>
        /// <param name="document">The parsed body.</param>
        public LoginBody(JsonDocument document)
        {
            _document = document;
        }

        /// <summary>Tells whether the member exists and is not JSON null.</summary>
        /// <param name="name">The member name.</param>
        /// <returns>True when present with a value other than null.</returns>
        public bool Has(string name) =>
            _document.RootElement.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

        /// <summary>Reads one member as a GUID.</summary>
        /// <param name="name">The member name.</param>
        /// <returns>The GUID, or null when absent, not a string or not a GUID (the caller then refuses it as invalid).</returns>
        public Guid? GuidOrNull(string name) =>
            _document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && System.Guid.TryParse(value.GetString(), out var id) ? id : null;

        /// <summary>Reads one member as text.</summary>
        /// <param name="name">The member name (case-sensitive, camelCase).</param>
        /// <returns>The string, or null when absent or not a string (the service then refuses it as invalid).</returns>
        public string? Text(string name) =>
            _document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        /// <summary>Releases the parsed document.</summary>
        public void Dispose() => _document.Dispose();
    }
}
