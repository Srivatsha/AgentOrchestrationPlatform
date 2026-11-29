// File: QueueDispatchEndpoints.cs
// The two internal, service-only routes of queue dispatch (build-queue-dispatch; brief D1; threat note queue-dispatch.md QD-C01, C05, C17, C18, C19):
//   POST /internal/v1/runs/{runId}/queue-items        body { queueId, content, reference?, batchId?, nodeKey }       svc.queues.add-from-run
//        201 { itemId, duplicate:false } | 200 { itemId, duplicate:true } (an exact replay) | 404 (one identical empty answer for every unreachable case) | 409 QUEUE_KEY_REUSED or
//        QUEUE_REFERENCE_EXISTS | 413 content too large | 422 shape and caps | 429 backlog full | 503 unavailable (nothing was added)
//   POST /internal/v1/runs/{runId}/queue-items/bulk   body { queueId, nodeKey, batchId?, onDuplicate?: "skip"|"fail", reportingFields?:[{name,type,value}], items:[{row, content, reference?, fields?}] }   svc.queues.add-from-run
//        201 { added, skipped, duplicate:false, itemIds } | 200 { ..., duplicate:true } (an exact replay) | 404 (the same one empty answer) | 409 QUEUE_KEY_REUSED or QUEUE_REFERENCE_EXISTS |
//        413 body over 8 MiB | 422 { code, title, row?, rule?, field? } (the row number, the rule or the field NAME, never a value) | 429 | 503. All rows or none.
//   POST /internal/v1/runs/{runId}/queue-items/read   body { queueId, nodeId, status?, batchId?, createdFrom?, createdTo?, maxItems, includeContent? }   svc.queues.read-from-run
//        200 { count, hasMore, items:[...] } | 404 | 413 answer too large | 422 shape | 503
// Both are declared .Audited(...).RequireCaller(PrincipalKind.Service, <svc permission>): a user token, a service token without the code and another service account's token are
// refused (and the 401/403 audited by the pipeline). The tenant is ONLY the validated token's (ITenantContextAccessor); the project comes from the run; the body carries no tenant,
// project, user or run identity, and an unknown member is refused (422 QUEUE_REQUEST_INVALID) rather than ignored. The body is read here, bounded (128 KiB add, 4 KiB read), so Kestrel
// never buffers more and an oversized body is 413 before any parsing. Every 4xx has a fixed text keyed by its code: no exception, binder message or input is echoed (QD-C18).
// This file holds no business logic: it parses, calls IRunQueueDispatchService and maps the code to a status. The service writes the audit records; the route sets Handled so the
// request pipeline writes nothing more.

using System.Text.Json;
using System.Text.Json.Serialization;

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.QueuesService.Application.Dispatch;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.PlatformApi;

/// <summary>The service permission codes of the queue dispatch routes (seeded in tenancy.ServicePermissions by migration 0075; held by agent-runner only).</summary>
public static class QueueDispatchPermissions
{
    /// <summary>Add one item from a run's Add to queue step.</summary>
    public const string AddFromRun = "svc.queues.add-from-run";

    /// <summary>Read items from a run's Read queue items step.</summary>
    public const string ReadFromRun = "svc.queues.read-from-run";
}

/// <summary>Wire body of the add route. Unknown members are refused.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AddQueueItemContract(Guid? QueueId, JsonElement? Content, string? Reference, string? BatchId, string? NodeKey, List<ReportingFieldContract>? Fields = null);

/// <summary>Wire shape of one reporting field: name, declared type (text, number, date, boolean) and value. Unknown members are refused.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportingFieldContract(string? Name, string? Type, JsonElement? Value);

/// <summary>Wire shape of one bulk row. Unknown members are refused.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BulkQueueRowContract(int? Row, JsonElement? Content, string? Reference, List<ReportingFieldContract>? Fields);

/// <summary>Wire body of the bulk add route. Unknown members are refused.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BulkQueueItemsContract(Guid? QueueId, string? NodeKey, string? BatchId, string? OnDuplicate, List<ReportingFieldContract>? ReportingFields, List<BulkQueueRowContract>? Items);

/// <summary>Wire body of the read route. Unknown members are refused.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReadQueueItemsContract(Guid? QueueId, string? NodeId, string? Status, string? BatchId, DateTimeOffset? CreatedFrom, DateTimeOffset? CreatedTo, int? MaxItems, bool? IncludeContent);

/// <summary>Maps the queue dispatch routes.</summary>
public static class QueueDispatchEndpoints
{
    /// <summary>The path prefix of the service-only routes.</summary>
    public const string InternalPrefix = "/internal/v1/runs";

    /// <summary>Largest add body in bytes (content is capped lower, after re-serialisation).</summary>
    public const int MaxAddBodyBytes = 128 * 1024;

    /// <summary>Largest bulk add body in bytes: 500 rows of up to 64 KiB would be 32 MiB, but the realistic row is far smaller, so the body is capped at 8 MiB (413 above it) and the per-row 64 KiB and 500 row limits still apply inside.</summary>
    public const int MaxBulkBodyBytes = 8 * 1024 * 1024;

    /// <summary>Largest read body in bytes.</summary>
    public const int MaxReadBodyBytes = 4 * 1024;

    private static readonly JsonSerializerOptions BodyOptions = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    private static readonly JsonSerializerOptions ResponseOptions = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Registers <c>POST /internal/v1/runs/{runId}/queue-items</c> and <c>POST /internal/v1/runs/{runId}/queue-items/read</c>.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder.</returns>
    public static IEndpointRouteBuilder MapQueueDispatchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(InternalPrefix);
        group.MapPost("/{runId:guid}/queue-items", AddAsync)
            .Audited(QueueDispatchAuditEventTypes.ItemAddedByRun)
            .RequireCaller(PrincipalKind.Service, QueueDispatchPermissions.AddFromRun);
        group.MapPost("/{runId:guid}/queue-items/bulk", AddBulkAsync)
            .Audited(QueueDispatchAuditEventTypes.ItemsBulkAddedByRun)
            .RequireCaller(PrincipalKind.Service, QueueDispatchPermissions.AddFromRun);
        group.MapPost("/{runId:guid}/queue-items/read", ReadAsync)
            .Audited(QueueDispatchAuditEventTypes.ItemsReadByRun)
            .RequireCaller(PrincipalKind.Service, QueueDispatchPermissions.ReadFromRun);
        return app;
    }

    /// <summary>Handles one add.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the bounded body; too large is 413, unreadable or with an unknown member is 422 (each audited Denied with the fixed code).
    /// 2. Require the members the route needs; a missing one is 422.
    /// 3. Call the service with the token's tenant and the route's run id; map its code to a status (QUEUE_NOT_FOUND is one identical empty 404).
    /// </remarks>
    private static async Task<IResult> AddAsync(Guid runId, HttpContext http, IRunQueueDispatchService service, IQueueDispatchAudit audit, ITenantContextAccessor tenant, CancellationToken ct)
    {
        var tenantId = tenant.Current.Value;
        var (body, refusal) = await ReadBodyAsync<AddQueueItemContract>(http, MaxAddBodyBytes, ct).ConfigureAwait(false);
        if (refusal is not null || body is null || body.QueueId is null || body.Content is null || string.IsNullOrEmpty(body.NodeKey))
        {
            var code = refusal ?? QueueDispatchCodes.RequestInvalid;
            await audit.RecordAsync(new DispatchAuditRecord(DispatchAuditKind.AddDenied, tenantId, null, null, runId, null, null, null, code), ct).ConfigureAwait(false);
            http.AuditFacts().Handled = true;
            return Refused(code);
        }

        var result = await service.AddAsync(
            tenantId,
            runId,
            new AddRunQueueItemRequest(body.QueueId.Value, body.Content.Value.GetRawText(), body.Reference, body.BatchId, body.NodeKey, ToFields(body.Fields)),
            ct).ConfigureAwait(false);
        http.AuditFacts().Handled = true;
        if (!result.Succeeded)
        {
            return Refused(result.Code!, null, null, result.Field);
        }

        var answer = new { itemId = result.ItemId, duplicate = result.Duplicate };
        return Results.Json(answer, ResponseOptions, statusCode: result.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status201Created);
    }

    /// <summary>Handles one bulk add.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the bounded body (8 MiB); too large is 413, unreadable or with an unknown member is 422 (audited Denied with the fixed code).
    /// 2. Require queueId, nodeKey and a non-empty items list; onDuplicate is "skip" (default) or "fail", anything else is 422; every row needs a row number and content.
    /// 3. Call the service with the token's tenant and the route's run id; map its code (QUEUE_NOT_FOUND is the one identical empty 404; a row or field problem names the row number, the rule
    ///    or the field name only).
    /// 4. Answer { added, skipped, duplicate, itemIds }: 201 for a new write, 200 for an exact replay.
    /// </remarks>
    private static async Task<IResult> AddBulkAsync(Guid runId, HttpContext http, IRunQueueDispatchService service, IQueueDispatchAudit audit, ITenantContextAccessor tenant, CancellationToken ct)
    {
        var tenantId = tenant.Current.Value;
        var (body, refusal) = await ReadBodyAsync<BulkQueueItemsContract>(http, MaxBulkBodyBytes, ct).ConfigureAwait(false);
        var onDuplicate = body?.OnDuplicate ?? "skip";
        if (refusal is not null || body is null || body.QueueId is null || string.IsNullOrEmpty(body.NodeKey) || body.Items is null || body.Items.Count == 0
            || (onDuplicate != "skip" && onDuplicate != "fail")
            || body.Items.Any(r => r is null || r.Row is null || r.Content is null))
        {
            var code = refusal ?? QueueDispatchCodes.RequestInvalid;
            await audit.RecordAsync(new DispatchAuditRecord(DispatchAuditKind.AddDenied, tenantId, null, null, runId, null, null, null, code, Rows: body?.Items?.Count), ct).ConfigureAwait(false);
            http.AuditFacts().Handled = true;
            return Refused(code);
        }

        var result = await service.AddBulkAsync(
            tenantId,
            runId,
            new AddBulkQueueItemsRequest(
                body.QueueId.Value,
                body.NodeKey,
                body.BatchId,
                onDuplicate == "skip",
                ToFields(body.ReportingFields),
                body.Items.Select(r => new BulkQueueRow(r.Row!.Value, r.Content!.Value.GetRawText(), r.Reference, ToFields(r.Fields))).ToList()),
            ct).ConfigureAwait(false);
        http.AuditFacts().Handled = true;
        if (!result.Succeeded)
        {
            return Refused(result.Code!, result.Row, result.Rule, result.Field);
        }

        var answer = new { added = result.Added, skipped = result.Skipped, duplicate = result.Duplicate, itemIds = result.ItemIds };
        return Results.Json(answer, ResponseOptions, statusCode: result.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status201Created);
    }

    /// <summary>Converts the wire fields to the Application shape; a field with a missing member keeps an empty name or type so the rules refuse it.</summary>
    /// <param name="fields">The wire fields, or null.</param>
    /// <returns>The fields, or null.</returns>
    private static IReadOnlyList<QueueReportingField>? ToFields(List<ReportingFieldContract>? fields) =>
        fields?.Select(f => new QueueReportingField(f?.Name ?? string.Empty, f?.Type ?? string.Empty, f?.Value ?? default)).ToList();

    /// <summary>Handles one read.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the bounded body; refuse as in the add route.
    /// 2. Require queueId, nodeId and maxItems.
    /// 3. Call the service; map the code; answer { count, hasMore, items } with null members omitted.
    /// </remarks>
    private static async Task<IResult> ReadAsync(Guid runId, HttpContext http, IRunQueueDispatchService service, IQueueDispatchAudit audit, ITenantContextAccessor tenant, CancellationToken ct)
    {
        var tenantId = tenant.Current.Value;
        var (body, refusal) = await ReadBodyAsync<ReadQueueItemsContract>(http, MaxReadBodyBytes, ct).ConfigureAwait(false);
        if (refusal is not null || body is null || body.QueueId is null || string.IsNullOrEmpty(body.NodeId) || body.MaxItems is null)
        {
            var code = refusal ?? QueueDispatchCodes.RequestInvalid;
            await audit.RecordAsync(new DispatchAuditRecord(DispatchAuditKind.ReadDenied, tenantId, null, null, runId, null, null, null, code), ct).ConfigureAwait(false);
            http.AuditFacts().Handled = true;
            return Refused(code);
        }

        var result = await service.ReadAsync(
            tenantId,
            runId,
            new ReadRunQueueItemsRequest(
                body.QueueId.Value, body.NodeId, body.Status, body.BatchId, body.CreatedFrom?.UtcDateTime, body.CreatedTo?.UtcDateTime, body.MaxItems.Value, body.IncludeContent ?? false),
            ct).ConfigureAwait(false);
        http.AuditFacts().Handled = true;
        if (!result.Succeeded)
        {
            return Refused(result.Code!);
        }

        return Results.Json(new { count = result.Items.Count, hasMore = result.HasMore, items = result.Items }, ResponseOptions);
    }

    /// <summary>Maps a dispatch code to its fixed-text answer; QUEUE_NOT_FOUND is the one identical empty 404.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The result.</returns>
    internal static IResult Refused(string code) => Refused(code, null, null, null);

    /// <summary>Maps a dispatch code to its fixed-text answer, adding the row number, rule or field NAME when the refusal concerns one (never a value).</summary>
    /// <param name="code">The code.</param>
    /// <param name="row">The row number, if any.</param>
    /// <param name="rule">The rule name, if any.</param>
    /// <param name="field">The field name, if any.</param>
    /// <returns>The result.</returns>
    internal static IResult Refused(string code, int? row, string? rule, string? field)
    {
        if (code == QueueDispatchCodes.QueueNotFound)
        {
            return Results.NotFound();
        }

        var status = code switch
        {
            QueueDispatchCodes.ContentTooLarge or QueueDispatchCodes.ReadTooLarge => StatusCodes.Status413PayloadTooLarge,
            QueueDispatchCodes.BacklogFull => StatusCodes.Status429TooManyRequests,
            QueueDispatchCodes.KeyReused or QueueDispatchCodes.ReferenceExists => StatusCodes.Status409Conflict,
            QueueDispatchCodes.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status422UnprocessableEntity,
        };
        return Results.Json(new { code, title = QueueDispatchCodes.FixedText(code), row, rule, field }, ResponseOptions, statusCode: status);
    }

    /// <summary>Reads at most <paramref name="limit"/> bytes of the body and deserialises it, refusing unknown members.</summary>
    /// <returns>The body, or null with the fixed code (413 too large as ContentTooLarge, anything unreadable as RequestInvalid).</returns>
    private static async Task<(T? Body, string? Refusal)> ReadBodyAsync<T>(HttpContext http, int limit, CancellationToken ct)
        where T : class
    {
        if (http.Request.ContentLength is { } declared && declared > limit)
        {
            return (null, QueueDispatchCodes.ContentTooLarge);
        }

        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await http.Request.Body.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > limit)
                {
                    return (null, QueueDispatchCodes.ContentTooLarge);
                }
            }

            return (JsonSerializer.Deserialize<T>(buffer.ToArray(), BodyOptions), null);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            return (null, QueueDispatchCodes.ContentTooLarge);
        }
        catch (JsonException)
        {
            return (null, QueueDispatchCodes.RequestInvalid);
        }
    }
}
