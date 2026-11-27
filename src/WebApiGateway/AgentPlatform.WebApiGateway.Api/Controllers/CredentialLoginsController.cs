// File: CredentialLoginsController.cs
// HTTP entry point of "logins by name" (build-browser-connection-wizard A4; threat note docs/architecture/threat-models/credential-logins.md), REVISED by revision 3 of build-project-connections
// (owner, 2026-11-26: logins come only from the vault; the Console and the platform NEVER take a username or password). Routes:
//   GET  /api/v1/credential-logins/capabilities          { canAdd, reason }: whether the caller may add a login. Decided by permissions only (connectors.manage): no login store is needed.
//   GET  /api/v1/credential-logins?connectionType=&mailboxProtocol=   the saved logins (Credential assets) of browser, sql-server or mailbox the caller can reach, filtered by CredentialKindRule
//                                                        (mailboxProtocol imap|graph optional): [{ assetId, name, projectId, targetType, scopeName, connectionCount, activeConnectionCount,
//                                                        kind, kindLabel, vault: { status, result, checkedAt } }]. Never a value.
//   POST /api/v1/credential-logins                       { connectionId, loginName, kind, projectId? } -> 201 { assetId, loginName, targetType, scopeName, kind, vaultEntryName, fields }.
//                                                        Creates ONLY the scope row and the Credential asset (with its kind); it writes NOTHING to the vault and queues a vault check.
//                                                        vaultEntryName is the LOGICAL name the vault team stores the login under (CredentialSecretNaming; the client never sends any part of it) and fields
//                                                        the secret field names the platform reads for that kind. The connection comes from connectionId (name, type and mailbox protocol read server-side,
//                                                        tenant-scoped; unknown = the same 404). Without a connection yet (the wizard's Sign-in step) the body may carry connectionType and connectionName instead,
//                                                        for a tenant login only. With projectId the caller must administer the project. ANY value field (username, password, secret, apiKey, token, ...) is 400
//                                                        LOGIN_VALUES_NOT_ACCEPTED with "Logins are stored in your vault by your vault team; the platform never takes the values."; any other unknown member is 400 LOGIN_INVALID.
//   PUT  /api/v1/credential-logins/{assetId}             RETIRED: 410 LOGIN_REPLACE_RETIRED, "Change the login in your vault; the platform reads it from there at run time."
//   GET  /api/v1/credential-logins/{assetId}/usage       { name, kindLabel, scope, lastChangedAt, lastChangedByName, connections: [{ connectionId, connectionName, typeKey, projectName, status, via }] }: where the
//                                                        login's PAIR is used (never a value). The asset is resolved first (missing, another tenant's, an unreachable project's and a non-login type are the same 404);
//                                                        then agents.view is required (403), and for a SHARED asset also assets.manage, connectors.manage, connectors.publish or tenant Admin (403).
//   POST /api/v1/credential-logins/{assetId}/vault-check  202 { checkId }: asks the Credential Broker (through the check queue) whether the login's entry is in the vault. Same visibility rules as the usage
//                                                        route; 429 VAULT_CHECK_RATE_LIMITED (10 per user per 10 minutes, 60 per tenant per hour); an existing Pending check is returned instead of a new one.
//   GET  /api/v1/credential-logins/{assetId}/vault-check  { status, result, checkedAt, checkId }: the latest check of the asset's pair; status notChecked, Pending, Done or Failed; result Present, Absent or Unknown.
// No business logic here: every action calls CredentialLoginService. Tenant and user come from the validated principal through CatalogCallerGuard (database personas; user principals only: the class
// declares the user kind, so a service principal is refused). The client never sends a tenant, a user, a scope, a target type or any part of a vault entry name.
//
// SECRET HANDLING. The create route reads the request body BY HAND (at most 8 KiB, a JSON object) instead of model binding, so (1) no value can reach a model-state error, a binder message or the audited
// pipeline's argument harvest (there is no body parameter), (2) a malformed body gets a fixed 400 that echoes nothing, and (3) a body that carries a value field is refused before anything is read from it
// other than the member NAMES (the message is fixed; the member name is never echoed). Every response carries Cache-Control: no-store and never contains a username or password.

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

/// <summary>Saved logins: list, capabilities, create (a pointer, never a value), the retired replace, usage and vault checks.</summary>
[ApiController]
[Route("api/v1/credential-logins")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class CredentialLoginsController : CatalogControllerBase
{
    private const string AssetsManage = "assets.manage";

    /// <summary>The members a create body may carry; every other member is refused (value-shaped ones with their own code).</summary>
    private static readonly HashSet<string> AllowedMembers = new(StringComparer.Ordinal)
    {
        "connectionId", "connectionType", "connectionName", "mailboxProtocol", "loginName", "kind", "projectId",
    };

    /// <summary>Member names that mean the client is sending a login value (compared case-insensitively). Refused with LOGIN_VALUES_NOT_ACCEPTED.</summary>
    private static readonly HashSet<string> ValueMembers = new(StringComparer.OrdinalIgnoreCase)
    {
        "username", "user", "password", "passwd", "pass", "secret", "clientSecret", "clientId", "tenantId", "apiKey", "token", "accessToken", "value", "credentials", "credential", "privateKey", "passphrase", "fields",
    };

    private readonly CredentialLoginService _service;
    private readonly CatalogCallerGuard _guard;
    private readonly IProjectConnectionLinkService _links;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The login service.</param>
    /// <param name="guard">Resolves the caller (tenant and user from validated claims) and re-checks a permission server-side.</param>
    /// <param name="links">Reads a connection's name, type and mailbox protocol (SE-A05).</param>
    public CredentialLoginsController(CredentialLoginService service, CatalogCallerGuard guard, IProjectConnectionLinkService links)
    {
        _service = service;
        _guard = guard;
        _links = links;
    }

    /// <summary>Tells the Console whether a login can be added by this caller.</summary>
    /// <returns>200 { canAdd, reason }.</returns>
    /// <remarks>Steps: no-store; require connectors.manage; answer the service's capabilities (permissions only; no store is needed because the platform never writes a login).</remarks>
    [HttpGet("capabilities")]
    public Task<IActionResult> Capabilities() => LoginRunAsync(async () =>
    {
        await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var capabilities = _service.GetCapabilities();
        return Ok(new CredentialLoginCapabilitiesHttpResponse(capabilities.CanAdd, capabilities.Reason));
    });

    /// <summary>Lists the saved logins of one connection type that the caller can reach.</summary>
    /// <param name="connectionType">browser, sql-server or mailbox.</param>
    /// <param name="mailboxProtocol">Optional imap or graph for a mailbox list: the kind rule filters exactly as the link choices do.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the logins with kind, kindLabel and vault { status, result, checkedAt }; 400 LOGIN_TYPE_NOT_SUPPORTED for any other type, LOGIN_INVALID for another protocol.</returns>
    /// <remarks>Steps: no-store; require connectors.manage; ask the service (tenant-wide assets, plus project assets the caller can reach through IProjectAccessPolicy, filtered by the kind rule, with the latest vault check from one set-based read).</remarks>
    [HttpGet]
    public Task<IActionResult> List([FromQuery] string? connectionType, [FromQuery] string? mailboxProtocol, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var logins = await _service.ListAsync(tenantId, userId, connectionType, cancellationToken, mailboxProtocol).ConfigureAwait(false);
        return Ok(logins.Select(l => new SavedLoginHttpResponse(
            l.AssetId, l.Name, l.ProjectId, l.TargetType, l.ScopeName, l.ConnectionCount, l.ActiveConnectionCount, l.Kind, l.KindLabel,
            new SavedLoginVaultHttpResponse((l.Vault ?? new VaultCheckState("notChecked", null, null, null)).Status, l.Vault?.Result, l.Vault?.CheckedAt))).ToList());
    });

    /// <summary>Creates a login: the scope row and the Credential asset (with its kind). Nothing is written to the vault; the platform derives the scope and the target type.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>201 { assetId, loginName, targetType, scopeName, kind, vaultEntryName, fields }; 400, 403, 404, 409, 413, 429 with a fixed code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. no-store; read the body by hand (8 KiB cap, JSON object) so the optional projectId can choose the gate; anything else is a fixed 400 or 413 that echoes nothing.
    /// 2. Without a projectId: require connectors.manage and assets.manage (the Credential asset is created through the Assets service). With a projectId: require assets.manage; the service checks that
    ///    the caller reaches (404) and administers (403 PROJECT_ADMIN_REQUIRED) the project, and connectors.manage is not required.
    /// 3. A member that names a value (username, password, secret, apiKey, token and the like) is refused 400 LOGIN_VALUES_NOT_ACCEPTED (audited Denied); any other member outside the allow-list is 400 LOGIN_INVALID.
    /// 4. The connection comes from connectionId (name, type and mailbox protocol read server-side; unknown = the same 404), or, for a tenant login before the connection exists, from connectionType and connectionName.
    /// 5. Call the service (it validates, derives, checks the kind, rate-limits, writes the REQUIRED Granted audit record, registers the scope, creates the asset and queues a vault check) and answer 201 with ids,
    ///    names, the kind, the logical vault entry name and the secret field names only.
    /// </remarks>
    [Audited(CredentialLoginAuditEventTypes.Created, Required = true)]
    [RequestSizeLimit(CredentialLoginRules.MaxBodyBytes)]
    [HttpPost]
    public Task<IActionResult> Create(CancellationToken cancellationToken) => LoginRunAsync(async () =>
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

        foreach (var member in body.MemberNames())
        {
            if (ValueMembers.Contains(member))
            {
                throw await _service.RefuseValuesAsync(tenantId, userId, projectId).ConfigureAwait(false);
            }
        }

        if (body.MemberNames().Any(member => !AllowedMembers.Contains(member)))
        {
            throw new CredentialLoginException("LOGIN_INVALID", 400, "The request has a member that is not accepted.");
        }

        LoginConnection connection;
        if (body.Has("connectionId") || hasProject)
        {
            // SE-A05: the connection is named by id and its name, type and mailbox protocol are read server-side; connectionName, connectionType and mailboxProtocol from the client are ignored. Unknown = the same 404.
            var connectionId = body.GuidOrNull("connectionId");
            if (connectionId is null)
            {
                throw new CredentialLoginException("LOGIN_INVALID", 400, "The connectionId is missing or not acceptable.", "connectionId");
            }

            var info = await _links.FindConnectionLoginInfoAsync(connectionId.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new CredentialLoginException("NOT_FOUND", 404, "The requested item was not found.");
            connection = new LoginConnection(info.TypeKey, info.Name, info.MailboxProtocol);
        }
        else
        {
            var protocol = body.Text("mailboxProtocol");
            if (body.Has("mailboxProtocol") && !(protocol is not null && (protocol.Equals("imap", StringComparison.OrdinalIgnoreCase) || protocol.Equals("graph", StringComparison.OrdinalIgnoreCase))))
            {
                throw new CredentialLoginException("LOGIN_INVALID", 400, "The mailboxProtocol is missing or not acceptable.", "mailboxProtocol");
            }

            connection = new LoginConnection(body.Text("connectionType"), body.Text("connectionName"), protocol);
        }

        var created = await _service.CreateAsync(tenantId, userId, connection, body.Text("loginName"), body.Text("kind"), projectId, cancellationToken).ConfigureAwait(false);
        return StatusCode(
            StatusCodes.Status201Created,
            new CreatedLoginHttpResponse(created.AssetId, created.LoginName, created.TargetType, created.ScopeName, created.Kind, created.VaultEntryName, created.Fields));
    });

    /// <summary>RETIRED (revision 3): replacing a login is done in the vault; the platform never takes the value.</summary>
    /// <param name="assetId">The Credential asset (ignored).</param>
    /// <returns>410 with code LOGIN_REPLACE_RETIRED and the plain message.</returns>
    /// <remarks>Steps: no-store; read nothing from the body; answer the fixed 410. The declared (not required) audit event makes the pipeline write one Denied row with reason LOGIN_REPLACE_RETIRED (SE-R3-01); no value was received or stored and the row carries only the asset id.</remarks>
    [Audited(CredentialLoginAuditEventTypes.Replaced, IdAttribute = "assetId")]
    [HttpPut("{assetId:guid}")]
    public Task<IActionResult> Replace(Guid assetId) => LoginRunAsync(() =>
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status410Gone, title: "Change the login in your vault; the platform reads it from there at run time.");
        problem.Extensions["code"] = "LOGIN_REPLACE_RETIRED";
        return Task.FromResult<IActionResult>(new ObjectResult(problem) { StatusCode = StatusCodes.Status410Gone });
    });

    /// <summary>Reads where a login is used: the connections and project links on its pair. Never a value.</summary>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 { name, kindLabel, scope, lastChangedAt, lastChangedByName, connections }; 403 FORBIDDEN or 404 (the same body for every miss).</returns>
    /// <remarks>Steps: no-store; read which permissions the caller holds (agents.view; assets.manage, connectors.manage, connectors.publish or tenant Admin), from database personas, never the request; the service finds the asset FIRST (a project asset needs reach, a non-login type is refused; any miss is the same 404), then requires agents.view (and, for a shared asset, a managing permission) or answers 403, reads the usage by pair and masks the project name of a link the caller cannot reach.</remarks>
    [HttpGet("{assetId:guid}/usage")]
    public Task<IActionResult> Usage(Guid assetId, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId, canViewAgents, canSeeSharedUsage) = await VisibilityAsync().ConfigureAwait(false);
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

    /// <summary>Asks the Credential Broker (through the check queue) whether the login's entry is in the vault.</summary>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>202 { checkId }; 403 FORBIDDEN or 404 (as the usage route); 429 VAULT_CHECK_RATE_LIMITED.</returns>
    /// <remarks>Steps: no-store; resolve the usage route's visibility; the service finds the asset first (404), requires the permissions (403), takes a rate-limit slot (429), writes the REQUIRED Granted audit record and queues the check (an existing Pending one is returned). This process never asks the vault.</remarks>
    [Audited(CredentialLoginAuditEventTypes.VaultCheckRequested, Required = true, IdAttribute = "assetId")]
    [HttpPost("{assetId:guid}/vault-check")]
    public Task<IActionResult> RequestVaultCheck(Guid assetId, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId, canViewAgents, canSeeSharedUsage) = await VisibilityAsync().ConfigureAwait(false);
        var requested = await _service.RequestVaultCheckAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status202Accepted, new VaultCheckRequestedHttpResponse(requested.CheckId));
    });

    /// <summary>Reads the latest vault check of the login's pair.</summary>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 { status, result, checkedAt, checkId } (status notChecked when none); 403 or 404 as the usage route.</returns>
    /// <remarks>Steps: no-store; resolve the usage route's visibility; the service finds the asset first and reads the latest row of the tenant's pair. This process never asks the vault.</remarks>
    [HttpGet("{assetId:guid}/vault-check")]
    public Task<IActionResult> GetVaultCheck(Guid assetId, CancellationToken cancellationToken) => LoginRunAsync(async () =>
    {
        var (tenantId, userId, canViewAgents, canSeeSharedUsage) = await VisibilityAsync().ConfigureAwait(false);
        var state = await _service.GetVaultCheckAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        return Ok(new VaultCheckHttpResponse(state.Status, state.Result, state.CheckedAt, state.CheckId));
    });

    /// <summary>Resolves the caller and which permissions it holds for the usage and vault-check routes (from database personas, never the request).</summary>
    /// <returns>Tenant, user, agents.view, and whether a shared asset's usage may be seen (assets.manage, connectors.manage, connectors.publish or tenant Admin).</returns>
    private async Task<(Guid TenantId, Guid UserId, bool CanViewAgents, bool CanSeeSharedUsage)> VisibilityAsync()
    {
        var (tenantId, userId) = _guard.Current();
        var canViewAgents = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var canSeeSharedUsage = await _guard.HoldsAsync(tenantId, userId, AssetsManage).ConfigureAwait(false)
            || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false)
            || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false)
            || await _guard.IsTenantAdministratorAsync(tenantId, userId).ConfigureAwait(false);
        return (tenantId, userId, canViewAgents, canSeeSharedUsage);
    }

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

    /// <summary>A parsed create body; reads string members only.</summary>
    private sealed class LoginBody : IDisposable
    {
        private readonly JsonDocument _document;

        /// <summary>Wraps a parsed document.</summary>
        /// <param name="document">The parsed body.</param>
        public LoginBody(JsonDocument document)
        {
            _document = document;
        }

        /// <summary>Lists the member names of the body (names only, never values).</summary>
        /// <returns>The names.</returns>
        public IEnumerable<string> MemberNames() => _document.RootElement.EnumerateObject().Select(p => p.Name).ToList();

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
