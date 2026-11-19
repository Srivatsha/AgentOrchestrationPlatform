// File: AuditEventsController.cs
// The Admin read API of the shared audit log:  GET /api/v1/audit/events
//
// Who: a USER with the audit.read permission (granted to the Admin persona by migration 0049; the permission machinery decides, no role name is checked
// here). The policy is a USER policy, so a service principal is refused (403) like on every other Admin route; a user without the permission gets 403.
// What they see: ONLY their own tenant's rows. The tenant comes from the validated principal, never from a parameter; rows with no tenant (an
// authentication failure that never got a tenant) and other tenants' rows are never returned, because the query is always filtered by that tenant id on the
// server. Paging: newest first, page size 1..200 (larger is clamped to 200), an opaque numeric cursor. Filters: category, eventType, from, to (UTC),
// clientId, userId, outcome, runId. Every parameter is validated and bound as a SQL parameter in the store.
// Reading the audit log is itself audited (event audit.read, with the number of rows returned and the category/event type filters only); a failure to write
// that event does not block the read but is logged.

using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.PlatformApi.Security.Principals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Api;

/// <summary>One audit row as the API returns it. No hash inputs beyond the row's own hash; no personal data (user ids, never emails).</summary>
public sealed record AuditEventHttpDto(
    long Sequence,
    Guid EventId,
    DateTime OccurredAtUtc,
    string Category,
    string EventType,
    string Outcome,
    string? ReasonCode,
    string? CorrelationId,
    string? TraceId,
    Guid? TenantId,
    Guid? ProjectId,
    Guid? RunId,
    Guid? WorkflowId,
    Guid? WorkflowVersionId,
    string? NodeId,
    string PrincipalType,
    Guid? ServiceAccountId,
    string? ClientId,
    Guid? UserId,
    string? PersonaAtTime,
    string? TokenId,
    string? TokenIssuer,
    string? TokenAudience,
    string? CallerIp,
    string? ForwardedFor,
    string? CallerHostReported,
    string? UserAgent,
    string? CalledMachine,
    int? CalledProcessId,
    string? CalledService,
    string? CalledServiceVersion,
    string? CalledEndpoint,
    string? TargetSystem,
    string? TargetType,
    string? ScopeName,
    string? Role,
    Guid? LeaseId,
    int? RequestedTtlSeconds,
    int? GrantedTtlSeconds,
    string? VaultProvider,
    int? DurationMs,
    JsonElement Attributes,
    string Hash);

/// <summary>A page of audit rows.</summary>
/// <param name="Items">Newest first.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null at the end.</param>
public sealed record AuditEventsHttpResponse(IReadOnlyList<AuditEventHttpDto> Items, long? NextCursor);

/// <summary>Admin-only read access to the audit log of the caller's tenant.</summary>
[ApiController]
[Route("api/v1/audit/events")]
[AuthorizeCaller(PrincipalKind.User, AuditPermissions.Read)]
public sealed class AuditEventsController : ControllerBase
{
    private readonly IAuditReader _reader;
    private readonly IAuditWriter _writer;
    private readonly ICallerPrincipalAccessor _principal;
    private readonly IPersonaAssignmentService _personas;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<AuditEventsController> _logger;

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Reads audit rows.</param>
    /// <param name="writer">Writes the audit.read event.</param>
    /// <param name="principal">The resolved caller (tenant and user come from here).</param>
    /// <param name="personas">Resolves the persona names recorded with the read event.</param>
    /// <param name="context">The ambient caller context of this request.</param>
    /// <param name="logger">Logs a failed audit.read write (exception type only).</param>
    public AuditEventsController(
        IAuditReader reader,
        IAuditWriter writer,
        ICallerPrincipalAccessor principal,
        IPersonaAssignmentService personas,
        IAuditCallerContextAccessor context,
        ILogger<AuditEventsController> logger)
    {
        _reader = reader;
        _writer = writer;
        _principal = principal;
        _personas = personas;
        _context = context;
        _logger = logger;
    }

    /// <summary>Lists audit events of the caller's tenant.</summary>
    /// <param name="category">Optional category.</param>
    /// <param name="eventType">Optional event type.</param>
    /// <param name="from">Optional earliest time (UTC, inclusive).</param>
    /// <param name="to">Optional latest time (UTC, exclusive).</param>
    /// <param name="clientId">Optional service client id.</param>
    /// <param name="userId">Optional user id.</param>
    /// <param name="outcome">Optional outcome: Granted, Denied or Error.</param>
    /// <param name="runId">Optional run id.</param>
    /// <param name="cursor">Optional cursor from a previous page.</param>
    /// <param name="pageSize">Page size, 1 to 200 (default 50).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with the page; 400 for a malformed filter; 401, 403 as on every protected route.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The policy has already required a USER principal holding audit.read.
    /// 2. Take the tenant from the resolved principal (a missing principal is 403) and validate the filters (outcome name, lengths, time order).
    /// 3. Query with the tenant filter always set, so other tenants' rows and null-tenant rows are unreachable.
    /// 4. Record the read as an audit event (best effort) and map the rows.
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery] string? category = null,
        [FromQuery] string? eventType = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? clientId = null,
        [FromQuery] Guid? userId = null,
        [FromQuery] string? outcome = null,
        [FromQuery] Guid? runId = null,
        [FromQuery] long? cursor = null,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var caller = _principal.Current;
        if (caller is null || caller.Kind != PrincipalKind.User)
        {
            return Forbid();
        }

        AuditOutcome? parsedOutcome = null;
        if (!string.IsNullOrWhiteSpace(outcome))
        {
            if (!Enum.TryParse<AuditOutcome>(outcome, ignoreCase: true, out var o) || !Enum.IsDefined(o))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "outcome must be Granted, Denied or Error.");
            }

            parsedOutcome = o;
        }

        if ((category?.Length ?? 0) > 40 || (eventType?.Length ?? 0) > 100 || (clientId?.Length ?? 0) > 128)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A filter is too long.");
        }

        if (from is not null && to is not null && from > to)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "'from' must not be after 'to'.");
        }

        var page = await _reader.QueryAsync(
            new AuditQuery
            {
                TenantId = caller.TenantId,
                Category = category,
                EventType = eventType,
                FromUtc = from?.UtcDateTime,
                ToUtc = to?.UtcDateTime,
                ClientId = clientId,
                UserId = userId,
                Outcome = parsedOutcome,
                RunId = runId,
                BeforeSequence = cursor,
                PageSize = Math.Clamp(pageSize, 1, AuditQuery.MaxPageSize),
            },
            cancellationToken).ConfigureAwait(false);

        await RecordReadAsync(caller, page.Items.Count, category, eventType, cancellationToken).ConfigureAwait(false);
        return Ok(new AuditEventsHttpResponse(page.Items.Select(Map).ToList(), page.NextCursor));
    }

    /// <summary>Writes the audit.read event; a failure is logged and never blocks the read.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="returned">Rows returned.</param>
    /// <param name="category">The category filter.</param>
    /// <param name="eventType">The event type filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task RecordReadAsync(CallerPrincipal caller, int returned, string? category, string? eventType, CancellationToken cancellationToken)
    {
        try
        {
            var persona = await ResolvePersonaAsync(caller).ConfigureAwait(false);
            await _writer.AppendAsync(
                new AuditEvent
                {
                    Category = AuditEventTypes.AuditCategory,
                    EventType = AuditEventTypes.AuditRead,
                    Outcome = AuditOutcome.Granted,
                    TenantId = caller.TenantId,
                    Caller = _context.Current with { PersonaAtTime = persona },
                    Attributes = new Dictionary<string, object?> { ["returned"] = returned, ["filterCategory"] = category, ["filterEventType"] = eventType },
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The audit.read event could not be written ({FailureType}).", ex.GetType().Name);
        }
    }

    private async Task<string?> ResolvePersonaAsync(CallerPrincipal caller)
    {
        if (caller.UserId is not { } userId)
        {
            return null;
        }

        try
        {
            var personas = await _personas.ListAssignedAsync(caller.TenantId, userId).ConfigureAwait(false);
            return string.Join(",", personas.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static AuditEventHttpDto Map(AuditRecord r)
    {
        using var attributes = JsonDocument.Parse(r.AttributesJson);
        return new AuditEventHttpDto(
            r.Sequence, r.EventId, r.OccurredAtUtc, r.Category, r.EventType, r.Outcome, r.ReasonCode, r.CorrelationId, r.TraceId, r.TenantId, r.ProjectId, r.RunId,
            r.WorkflowId, r.WorkflowVersionId, r.NodeId, r.PrincipalType, r.ServiceAccountId, r.ClientId, r.UserId, r.PersonaAtTime, r.TokenId, r.TokenIssuer,
            r.TokenAudience, r.CallerIp, r.ForwardedFor, r.CallerHostReported, r.UserAgent, r.CalledMachine, r.CalledProcessId, r.CalledService,
            r.CalledServiceVersion, r.CalledEndpoint, r.TargetSystem, r.TargetType, r.ScopeName, r.Role, r.LeaseId, r.RequestedTtlSeconds, r.GrantedTtlSeconds,
            r.VaultProvider, r.DurationMs, attributes.RootElement.Clone(), Convert.ToHexString(r.Hash).ToLowerInvariant());
    }
}

/// <summary>Permission codes of the audit component.</summary>
public static class AuditPermissions
{
    /// <summary>Read the audit log of the caller's tenant (migration 0049; Admin).</summary>
    public const string Read = "audit.read";
}
