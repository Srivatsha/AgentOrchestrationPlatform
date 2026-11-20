// File: AuditEventsController.cs
// The Admin read API of the shared audit log:
//   GET /api/v1/audit/events          one page of rows (JSON)
//   GET /api/v1/audit/events/export   the same filters as CSV, at most 10,000 rows (build-platform-audit)
//
// Who: a USER with the audit.read permission (granted to the Admin persona by migration 0050; the permission machinery decides, no role name is checked
// here). The policy is a USER policy, so a service principal is refused (403) like on every other Admin route; a user without the permission gets 403.
// What they see: ONLY their own tenant's rows. The tenant comes from the validated principal, never from a parameter; rows with no tenant (an
// authentication failure that never got a tenant) and other tenants' rows are never returned, because the query is always filtered by that tenant id on the
// server. Paging: newest first, page size 1..200 (larger is clamped to 200), an opaque numeric cursor. Filters: category, eventType, from, to (UTC),
// clientId, userId, outcome, runId, projectId and principalType (build-platform-audit). Every parameter is validated and bound as a SQL parameter.
//
// Field visibility (owner decision CC-F08, 2026-11-19; threat note T6): the tenant Admin projection is its OWN type (TenantAuditEventHttpDto) that does not
// have our machine name, process id, service name and version, internal endpoint, or the token id. Those columns stay in the store and the SIEM file for
// platform operators (IAuditReader, no HTTP route). Being a separate type, a column added to the store later cannot leak by default. The reported caller
// host is shown for service callers only. The CSV export uses the same projection.
//
// CSV export (threat note T7): same permission, same server-side tenant filter, same filters; at most 10,000 rows (header X-Audit-Row-Cap, and
// X-Audit-Truncated when more matched); every cell is quoted with doubled quotes, and a cell starting with =, +, -, @, tab or carriage return is prefixed
// with an apostrophe so a spreadsheet never evaluates it. The export is itself audited (audit.exported: row count, truncation, filter codes), and that
// write is REQUIRED: it happens before the file is returned, and if it fails the answer is 503 with no rows.
// Reading a page is audited too (audit.read, best effort, as before).

using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.PlatformApi.Security.Principals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Api;

/// <summary>
/// One audit row as a TENANT ADMIN sees it (CC-F08): caller identity, caller IP, forwarded hop and user agent (and the reported host of a service caller),
/// never the called side (machine, process, service, version, endpoint) or the token id. No personal data (user ids, never emails).
/// </summary>
public sealed record TenantAuditEventHttpDto(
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
    string? TokenIssuer,
    string? TokenAudience,
    string? CallerIp,
    string? ForwardedFor,
    string? CallerHostReported,
    string? UserAgent,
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
public sealed record AuditEventsHttpResponse(IReadOnlyList<TenantAuditEventHttpDto> Items, long? NextCursor);

/// <summary>The audit read API's own event type (the export).</summary>
public sealed class AuditApiEventTypes : IAuditEventTypeProvider
{
    /// <summary>The CSV export was taken (required write).</summary>
    public const string AuditExported = "audit.exported";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            AuditExported,
            AuditEventTypes.AuditCategory,
            AuditAttributeSpec.Integer("returned", loggable: true),
            AuditAttributeSpec.Flag("truncated", loggable: true),
            AuditAttributeSpec.Text("filterCategory", 40, loggable: true),
            AuditAttributeSpec.Text("filterEventType", 100, loggable: true),
            AuditAttributeSpec.Text("filterOutcome", 10, loggable: true),
            AuditAttributeSpec.Text("filterPrincipalType", 10, loggable: true),
            AuditAttributeSpec.Identifier("filterProjectId", loggable: true),
            AuditAttributeSpec.Identifier("filterUserId", loggable: true),
            AuditAttributeSpec.Identifier("filterRunId", loggable: true)),
    };
}

/// <summary>Admin-only read access to the audit log of the caller's tenant.</summary>
[ApiController]
[Route("api/v1/audit/events")]
[AuthorizeCaller(PrincipalKind.User, AuditPermissions.Read)]
public sealed class AuditEventsController : ControllerBase
{
    /// <summary>The most rows one CSV export returns in production (the default of <see cref="AuditOptions.ExportRowCap"/>; tests may lower it).</summary>
    public const int ExportRowCap = AuditOptions.DefaultExportRowCap;

    private static readonly System.Text.RegularExpressions.Regex FilterTextSafe =
        new("^[A-Za-z0-9._:-]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly string[] CsvColumns =
    {
        "Sequence", "EventId", "OccurredAtUtc", "Category", "EventType", "Outcome", "ReasonCode", "CorrelationId", "TraceId", "TenantId", "ProjectId", "RunId",
        "WorkflowId", "WorkflowVersionId", "NodeId", "PrincipalType", "ServiceAccountId", "ClientId", "UserId", "PersonaAtTime", "TokenIssuer", "TokenAudience",
        "CallerIp", "ForwardedFor", "CallerHostReported", "UserAgent", "TargetSystem", "TargetType", "ScopeName", "Role", "LeaseId", "RequestedTtlSeconds",
        "GrantedTtlSeconds", "VaultProvider", "DurationMs", "Attributes", "Hash",
    };

    private readonly IAuditReader _reader;
    private readonly IAuditWriter _writer;
    private readonly ICallerPrincipalAccessor _principal;
    private readonly IPersonaAssignmentService _personas;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<AuditEventsController> _logger;
    private readonly int _exportRowCap;

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Reads audit rows.</param>
    /// <param name="writer">Writes the audit.read event.</param>
    /// <param name="principal">The resolved caller (tenant and user come from here).</param>
    /// <param name="personas">Resolves the persona names recorded with the read event.</param>
    /// <param name="context">The ambient caller context of this request.</param>
    /// <param name="logger">Logs a failed audit.read write (exception type only).</param>
    /// <param name="options">The audit options (the CSV export row cap; 10,000 unless a test host lowers it).</param>
    public AuditEventsController(
        IAuditReader reader,
        IAuditWriter writer,
        ICallerPrincipalAccessor principal,
        IPersonaAssignmentService personas,
        IAuditCallerContextAccessor context,
        ILogger<AuditEventsController> logger,
        AuditOptions options)
    {
        _exportRowCap = options.ExportRowCap > 0 ? options.ExportRowCap : ExportRowCap;
        _reader = reader;
        _writer = writer;
        _principal = principal;
        _personas = personas;
        _context = context;
        _logger = logger;
    }

    /// <summary>Lists audit events of the caller's tenant.</summary>
    /// <param name="filter">The filters (category, eventType, from, to, clientId, userId, outcome, runId, projectId, principalType).</param>
    /// <param name="cursor">Optional cursor from a previous page.</param>
    /// <param name="pageSize">Page size, 1 to 200 (default 50).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with the page; 400 for a malformed filter; 401, 403 as on every protected route.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The policy has already required a USER principal holding audit.read.
    /// 2. Take the tenant from the resolved principal (a missing principal is 403) and validate the filters.
    /// 3. Query with the tenant filter always set, so other tenants' rows and null-tenant rows are unreachable.
    /// 4. Record the read as an audit event (best effort) and map the rows to the tenant projection (CC-F08).
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] AuditFilterHttpQuery filter, [FromQuery] long? cursor = null, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        var caller = _principal.Current;
        if (caller is null || caller.Kind != PrincipalKind.User)
        {
            return Forbid();
        }

        if (BuildQuery(filter, caller.TenantId, out var problem) is not { } query)
        {
            return problem!;
        }

        var page = await _reader.QueryAsync(query with { BeforeSequence = cursor, PageSize = Math.Clamp(pageSize, 1, AuditQuery.MaxPageSize) }, cancellationToken).ConfigureAwait(false);
        await RecordReadAsync(caller, page.Items.Count, filter.Category, filter.EventType, cancellationToken).ConfigureAwait(false);
        return Ok(new AuditEventsHttpResponse(page.Items.Select(ToTenantView).ToList(), page.NextCursor));
    }

    /// <summary>Exports the caller's tenant's audit events matching the filters as CSV (at most <see cref="ExportRowCap"/> rows, newest first).</summary>
    /// <param name="filter">The same filters as the list.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 text/csv; 400 for a malformed filter; 503 when the export could not be audited (no rows returned).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Same caller, tenant and filter rules as the list.
    /// 2. Read pages of 200 newest first until the cap; note whether more rows matched (truncated).
    /// 3. Write audit.exported (row count, truncation, filter codes) BEFORE returning anything: a failure propagates and the answer is 503 with no rows.
    /// 4. Render the CSV from the tenant projection (CC-F08) with formula-injection protection; state the cap and truncation in response headers.
    /// </remarks>
    [Audited(AuditApiEventTypes.AuditExported, Required = true)]
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] AuditFilterHttpQuery filter, CancellationToken cancellationToken = default)
    {
        var caller = _principal.Current;
        if (caller is null || caller.Kind != PrincipalKind.User)
        {
            return Forbid();
        }

        if (BuildQuery(filter, caller.TenantId, out var problem) is not { } query)
        {
            return problem!;
        }

        var rows = new List<AuditRecord>();
        long? before = null;
        var truncated = false;
        while (true)
        {
            var page = await _reader.QueryAsync(query with { BeforeSequence = before, PageSize = AuditQuery.MaxPageSize }, cancellationToken).ConfigureAwait(false);
            foreach (var row in page.Items)
            {
                if (rows.Count == _exportRowCap)
                {
                    truncated = true;
                    break;
                }

                rows.Add(row);
            }

            if (truncated || page.NextCursor is null)
            {
                break;
            }

            if (rows.Count == _exportRowCap)
            {
                truncated = true;
                break;
            }

            before = page.NextCursor;
        }

        // PA-F07: the export is not a project, run or workflow event; the filter ids go only to the filter attributes. PA-F08: filter text passes the
        // identifier-safe check in the event builder ("invalid" otherwise), so free text such as an e-mail address never reaches the row.
        HttpContext.AuditFacts()
            .Withhold("projectId", "runId", "workflowId", "workflowVersionId")
            .Set("returned", rows.Count)
            .Set("truncated", truncated)
            .Set("filterCategory", filter.Category)
            .Set("filterEventType", filter.EventType)
            .Set("filterOutcome", query.Outcome?.ToString())
            .Set("filterPrincipalType", query.PrincipalType?.ToString())
            .Set("filterProjectId", filter.ProjectId)
            .Set("filterUserId", filter.UserId)
            .Set("filterRunId", filter.RunId);
        await HttpContext.RequireAuditAsync(cancellationToken).ConfigureAwait(false);

        Response.Headers["X-Audit-Row-Cap"] = _exportRowCap.ToString(CultureInfo.InvariantCulture);
        Response.Headers["X-Audit-Truncated"] = truncated ? "true" : "false";
        Response.Headers.CacheControl = "no-store";
        var csv = RenderCsv(rows.Select(ToTenantView));
        return File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"audit-{DateTime.UtcNow:yyyyMMddTHHmmssZ}.csv");
    }

    /// <summary>Renders tenant rows as CSV: a header line, every cell quoted (quotes doubled), formula-leading cells prefixed with an apostrophe.</summary>
    /// <param name="rows">The rows.</param>
    /// <returns>The CSV text (CRLF line ends).</returns>
    public static string RenderCsv(IEnumerable<TenantAuditEventHttpDto> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", CsvColumns.Select(Cell))).Append("\r\n");
        foreach (var r in rows)
        {
            var values = new object?[]
            {
                r.Sequence, r.EventId, r.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture), r.Category, r.EventType, r.Outcome, r.ReasonCode, r.CorrelationId,
                r.TraceId, r.TenantId, r.ProjectId, r.RunId, r.WorkflowId, r.WorkflowVersionId, r.NodeId, r.PrincipalType, r.ServiceAccountId, r.ClientId, r.UserId,
                r.PersonaAtTime, r.TokenIssuer, r.TokenAudience, r.CallerIp, r.ForwardedFor, r.CallerHostReported, r.UserAgent, r.TargetSystem, r.TargetType,
                r.ScopeName, r.Role, r.LeaseId, r.RequestedTtlSeconds, r.GrantedTtlSeconds, r.VaultProvider, r.DurationMs, r.Attributes.GetRawText(), r.Hash,
            };
            sb.Append(string.Join(",", values.Select(v => Cell(v switch
            {
                null => string.Empty,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => v.ToString() ?? string.Empty,
            })))).Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>Quotes one CSV cell and neutralizes a leading formula character.</summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The quoted cell.</returns>
    public static string Cell(string value)
    {
        var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Validates the filters and builds the tenant-bound query.</summary>
    /// <param name="filter">The filters.</param>
    /// <param name="tenantId">The caller's tenant (from the validated principal).</param>
    /// <param name="problem">The 400 answer when a filter is malformed.</param>
    /// <returns>The query, or null with <paramref name="problem"/> set.</returns>
    /// <remarks>Steps: parse outcome and principal type by name (Granted/Denied/Error; User/Service/Anonymous); bound the text lengths; check the time order;
    /// always set the tenant.</remarks>
    private AuditQuery? BuildQuery(AuditFilterHttpQuery filter, Guid tenantId, out IActionResult? problem)
    {
        problem = null;
        AuditOutcome? outcome = null;
        if (!string.IsNullOrWhiteSpace(filter.Outcome))
        {
            if (!Enum.TryParse<AuditOutcome>(filter.Outcome, ignoreCase: true, out var o) || !Enum.IsDefined(o))
            {
                problem = Problem(statusCode: StatusCodes.Status400BadRequest, title: "outcome must be Granted, Denied or Error.");
                return null;
            }

            outcome = o;
        }

        AuditPrincipalType? principalType = null;
        if (!string.IsNullOrWhiteSpace(filter.PrincipalType))
        {
            if (!Enum.TryParse<AuditPrincipalType>(filter.PrincipalType, ignoreCase: true, out var p) || !Enum.IsDefined(p) || int.TryParse(filter.PrincipalType, out _))
            {
                problem = Problem(statusCode: StatusCodes.Status400BadRequest, title: "principalType must be User, Service or Anonymous.");
                return null;
            }

            principalType = p;
        }

        if ((filter.Category?.Length ?? 0) > 40 || (filter.EventType?.Length ?? 0) > 100 || (filter.ClientId?.Length ?? 0) > 128)
        {
            problem = Problem(statusCode: StatusCodes.Status400BadRequest, title: "A filter is too long.");
            return null;
        }

        if (filter.From is not null && filter.To is not null && filter.From > filter.To)
        {
            problem = Problem(statusCode: StatusCodes.Status400BadRequest, title: "'from' must not be after 'to'.");
            return null;
        }

        return new AuditQuery
        {
            TenantId = tenantId,
            Category = filter.Category,
            EventType = filter.EventType,
            FromUtc = filter.From?.UtcDateTime,
            ToUtc = filter.To?.UtcDateTime,
            ClientId = filter.ClientId,
            UserId = filter.UserId,
            Outcome = outcome,
            RunId = filter.RunId,
            ProjectId = filter.ProjectId,
            PrincipalType = principalType,
        };
    }

    /// <summary>Writes the audit.read event; a failure is logged and never blocks the read.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="returned">Rows returned.</param>
    /// <param name="category">The category filter.</param>
    /// <param name="eventType">The event type filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>Steps: resolve the persona; append audit.read with the row count and the filter text passed through SafeFilterText (PA-F08); a failure is
    /// logged by exception type and never changes the answer.</remarks>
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
                    Attributes = new Dictionary<string, object?> { ["returned"] = returned, ["filterCategory"] = SafeFilterText(category), ["filterEventType"] = SafeFilterText(eventType) },
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The audit.read event could not be written ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>A filter text as it may be recorded (PA-F08): the text itself when it is an identifier-safe token, otherwise "invalid"; null stays null.</summary>
    /// <param name="text">The caller's filter text.</param>
    /// <returns>The recordable text.</returns>
    internal static string? SafeFilterText(string? text) =>
        string.IsNullOrEmpty(text) ? null : text.Length <= 100 && FilterTextSafe.IsMatch(text) ? text : "invalid";

    /// <summary>Resolves the reader's persona names (null when unknown).</summary>
    /// <param name="caller">The caller.</param>
    /// <returns>The names, comma separated.</returns>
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

    /// <summary>Projects a stored row to the tenant Admin view (CC-F08): no called side, no token id; the reported host for service callers only.</summary>
    /// <param name="r">The stored row.</param>
    /// <returns>The tenant view.</returns>
    public static TenantAuditEventHttpDto ToTenantView(AuditRecord r)
    {
        using var attributes = JsonDocument.Parse(r.AttributesJson);
        return new TenantAuditEventHttpDto(
            r.Sequence, r.EventId, r.OccurredAtUtc, r.Category, r.EventType, r.Outcome, r.ReasonCode, r.CorrelationId, r.TraceId, r.TenantId, r.ProjectId, r.RunId,
            r.WorkflowId, r.WorkflowVersionId, r.NodeId, r.PrincipalType, r.ServiceAccountId, r.ClientId, r.UserId, r.PersonaAtTime, r.TokenIssuer, r.TokenAudience,
            r.CallerIp, r.ForwardedFor, r.PrincipalType == nameof(AuditPrincipalType.Service) ? r.CallerHostReported : null, r.UserAgent, r.TargetSystem,
            r.TargetType, r.ScopeName, r.Role, r.LeaseId, r.RequestedTtlSeconds, r.GrantedTtlSeconds, r.VaultProvider, r.DurationMs, attributes.RootElement.Clone(),
            Convert.ToHexString(r.Hash).ToLowerInvariant());
    }
}

/// <summary>The filters of the audit list and export (all optional; the tenant is never a filter).</summary>
public sealed record AuditFilterHttpQuery
{
    /// <summary>Gets the category.</summary>
    public string? Category { get; init; }

    /// <summary>Gets the event type.</summary>
    public string? EventType { get; init; }

    /// <summary>Gets the earliest time (UTC, inclusive).</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Gets the latest time (UTC, exclusive).</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Gets the service client id.</summary>
    public string? ClientId { get; init; }

    /// <summary>Gets the user id.</summary>
    public Guid? UserId { get; init; }

    /// <summary>Gets the outcome (Granted, Denied or Error).</summary>
    public string? Outcome { get; init; }

    /// <summary>Gets the run id.</summary>
    public Guid? RunId { get; init; }

    /// <summary>Gets the project id.</summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Gets the caller principal type (User, Service or Anonymous).</summary>
    public string? PrincipalType { get; init; }
}

/// <summary>Permission codes of the audit component.</summary>
public static class AuditPermissions
{
    /// <summary>Read the audit log of the caller's tenant (migration 0050; Admin).</summary>
    public const string Read = "audit.read";
}
