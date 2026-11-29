// File: HttpQueueDispatchClient.cs
// The real HTTP adapter over the Platform API's queue dispatch routes (build-queue-dispatch; threat note QD-C19). The HttpClient is registered with ServiceTokenHandler (a short-lived
// RS256 service token minted per request for the tenant of the ServiceCallScope this client opens), a hard timeout and a circuit breaker; there is deliberately NO automatic retry
// here: the executors decide, and a retry is safe only because the server's insert is idempotent per run, node and iteration.
// Mapping of answers (nothing from a body or an exception is ever returned except a code the platform defines):
//   200 / 201               success (200 on the add route means an exact replay: duplicate true)
//   404, 401, 403           QUEUE_NOT_FOUND (the run may not use this queue; one answer for every unreachable case)
//   409, 413, 422, 429      the body's "code" when it is one of QueueDispatchCodes.All, else QUEUE_REQUEST_INVALID; never retried
//   5xx, timeout, a refused connection, an open circuit, an unreadable success body   QUEUE_UNAVAILABLE, transient
// Logging: a status class and the exception type only; never a URL, a body, a reference or a batch id.

using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>HTTP implementation of <see cref="IQueueDispatchClient"/>.</summary>
public sealed class HttpQueueDispatchClient : IQueueDispatchClient
{
    private readonly HttpClient _http;
    private readonly ILogger<HttpQueueDispatchClient> _logger;

    /// <summary>Creates the client over an HttpClient that already has the Platform API base address and the service token handler.</summary>
    /// <param name="http">The configured client.</param>
    /// <param name="logger">Logs a failure class only.</param>
    public HttpQueueDispatchClient(HttpClient http, ILogger<HttpQueueDispatchClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Build the body with Utf8JsonWriter (content embedded as a JSON value, reference and batch id only when present).
    /// 2. POST inside a ServiceCallScope for the run's tenant; map the status per this file's header.
    /// 3. A 200 or 201 answer is parsed for itemId and duplicate; an unreadable success body is a transient failure (nothing was learned).
    /// </remarks>
    public async Task<QueueDispatchAddResponse> AddAsync(Guid tenantId, Guid runId, QueueDispatchAddRequest request, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("queueId", request.QueueId);
            writer.WritePropertyName("content");
            using (var content = JsonDocument.Parse(request.ContentJson))
            {
                content.RootElement.WriteTo(writer);
            }

            if (request.Reference is not null)
            {
                writer.WriteString("reference", request.Reference);
            }

            if (request.BatchId is not null)
            {
                writer.WriteString("batchId", request.BatchId);
            }

            if (request.FieldsJson is not null)
            {
                writer.WritePropertyName("fields");
                using var fields = JsonDocument.Parse(request.FieldsJson);
                fields.RootElement.WriteTo(writer);
            }

            writer.WriteString("nodeKey", request.NodeKey);
            writer.WriteEndObject();
        }

        var (status, body) = await PostAsync(tenantId, $"/internal/v1/runs/{runId}/queue-items", stream.ToArray(), cancellationToken).ConfigureAwait(false);
        if (status is HttpStatusCode.OK or HttpStatusCode.Created)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.TryGetProperty("itemId", out var id) && id.TryGetGuid(out var itemId))
                {
                    var duplicate = document.RootElement.TryGetProperty("duplicate", out var d) && d.ValueKind == JsonValueKind.True;
                    return new QueueDispatchAddResponse(null, false, itemId, duplicate);
                }
            }
            catch (JsonException)
            {
                // Fall through to the unavailable answer below.
            }

            return new QueueDispatchAddResponse(QueueDispatchCodes.Unavailable, true, null, false);
        }

        var (code, transient) = MapFailure(status, body);
        return new QueueDispatchAddResponse(code, transient, null, false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Build the body (queueId, nodeKey, optional batchId, onDuplicate, and one item per row with its row number, content, optional reference and fields).
    /// 2. POST to the bulk route inside a ServiceCallScope; map the status per this file's header.
    /// 3. A 200 or 201 answer is parsed for added, skipped, itemIds and duplicate; an unreadable success body is transient. A 409 or 422 also reads the code's row, field (only when it is a safe field name) and rule.
    /// </remarks>
    public async Task<QueueDispatchBulkResponse> AddBulkAsync(Guid tenantId, Guid runId, QueueDispatchBulkRequest request, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("queueId", request.QueueId);
            writer.WriteString("nodeKey", request.NodeKey);
            if (request.BatchId is not null)
            {
                writer.WriteString("batchId", request.BatchId);
            }

            writer.WriteString("onDuplicate", request.OnDuplicate);
            writer.WritePropertyName("items");
            writer.WriteStartArray();
            foreach (var item in request.Items)
            {
                writer.WriteStartObject();
                writer.WriteNumber("row", item.Row);
                writer.WritePropertyName("content");
                using (var content = JsonDocument.Parse(item.ContentJson))
                {
                    content.RootElement.WriteTo(writer);
                }

                if (item.Reference is not null)
                {
                    writer.WriteString("reference", item.Reference);
                }

                writer.WritePropertyName("fields");
                using (var fields = JsonDocument.Parse(item.FieldsJson))
                {
                    fields.RootElement.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var (status, body) = await PostAsync(tenantId, $"/internal/v1/runs/{runId}/queue-items/bulk", stream.ToArray(), cancellationToken).ConfigureAwait(false);
        if (status is HttpStatusCode.OK or HttpStatusCode.Created)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.TryGetProperty("added", out var added) && added.TryGetInt32(out var addedCount)
                    && root.TryGetProperty("skipped", out var skipped) && skipped.TryGetInt32(out var skippedCount)
                    && root.TryGetProperty("itemIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    var list = new List<Guid>();
                    foreach (var id in ids.EnumerateArray())
                    {
                        if (!id.TryGetGuid(out var itemId))
                        {
                            return new QueueDispatchBulkResponse(QueueDispatchCodes.Unavailable, true, null, null, null, 0, 0, Array.Empty<Guid>(), false);
                        }

                        list.Add(itemId);
                    }

                    var duplicate = root.TryGetProperty("duplicate", out var d) && d.ValueKind == JsonValueKind.True;
                    return new QueueDispatchBulkResponse(null, false, null, null, null, addedCount, skippedCount, list, duplicate);
                }
            }
            catch (JsonException)
            {
                // Fall through to the unavailable answer below.
            }

            return new QueueDispatchBulkResponse(QueueDispatchCodes.Unavailable, true, null, null, null, 0, 0, Array.Empty<Guid>(), false);
        }

        var (code, transient) = MapFailure(status, body);
        int? row = null;
        string? field = null;
        string? rule = null;
        if (!transient && (status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                row = root.TryGetProperty("row", out var r) && r.TryGetInt32(out var rowNumber) ? rowNumber : null;
                field = root.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String && QueueFieldRules.IsValidName(f.GetString()) ? f.GetString() : null;
                rule = root.TryGetProperty("rule", out var u) && u.ValueKind == JsonValueKind.String && u.GetString() is { Length: <= 32 } ruleText && ruleText.All(c => char.IsAsciiLetter(c) || c == '_') ? ruleText : null;
            }
            catch (JsonException)
            {
                // No details: the code alone is the answer.
            }
        }

        return new QueueDispatchBulkResponse(code, transient, row, field, rule, 0, 0, Array.Empty<Guid>(), false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Build the body (queue, node id, optional filters as ISO 8601 UTC text, maxItems, includeContent).
    /// 2. POST inside a ServiceCallScope; map failures as for the add.
    /// 3. On 200 return the items array as JSON text and the hasMore flag.
    /// </remarks>
    public async Task<QueueDispatchReadResponse> ReadAsync(Guid tenantId, Guid runId, QueueDispatchReadRequest request, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("queueId", request.QueueId);
            writer.WriteString("nodeId", request.NodeId);
            if (request.Status is not null)
            {
                writer.WriteString("status", request.Status);
            }

            if (request.BatchId is not null)
            {
                writer.WriteString("batchId", request.BatchId);
            }

            if (request.CreatedFrom is { } from)
            {
                writer.WriteString("createdFrom", DateTime.SpecifyKind(from, DateTimeKind.Utc).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            }

            if (request.CreatedTo is { } to)
            {
                writer.WriteString("createdTo", DateTime.SpecifyKind(to, DateTimeKind.Utc).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            }

            writer.WriteNumber("maxItems", request.MaxItems);
            writer.WriteBoolean("includeContent", request.IncludeContent);
            writer.WriteEndObject();
        }

        var (status2, body) = await PostAsync(tenantId, $"/internal/v1/runs/{runId}/queue-items/read", stream.ToArray(), cancellationToken).ConfigureAwait(false);
        if (status2 == HttpStatusCode.OK)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var items = document.RootElement.TryGetProperty("items", out var array) && array.ValueKind == JsonValueKind.Array ? array.GetRawText() : "[]";
                var hasMore = document.RootElement.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True;
                return new QueueDispatchReadResponse(null, false, hasMore, items);
            }
            catch (JsonException)
            {
                return new QueueDispatchReadResponse(QueueDispatchCodes.Unavailable, true, false, null);
            }
        }

        var (code, transient) = MapFailure(status2, body);
        return new QueueDispatchReadResponse(code, transient, false, null);
    }

    /// <summary>Posts a JSON body inside a tenant scope; a transport failure or timeout is reported as a 503 so it maps to the transient code.</summary>
    private async Task<(HttpStatusCode Status, string Body)> PostAsync(Guid tenantId, string path, byte[] json, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = ServiceCallScope.ForTenant(tenantId);
            using var content = new ByteArrayContent(json);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await _http.PostAsync(path, content, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (response.StatusCode, text);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Any failure before an answer arrived (a refused connection, a timeout, an open circuit) is the transient kind; only the host's own cancellation is rethrown.
            _logger.LogWarning("A queue dispatch call failed before an answer arrived ({FailureType}).", ex.GetType().Name);
            return (HttpStatusCode.ServiceUnavailable, string.Empty);
        }
    }

    /// <summary>Maps a non-success answer to a stable code and whether it is the transient kind.</summary>
    private (string Code, bool Transient) MapFailure(HttpStatusCode status, string body)
    {
        var number = (int)status;
        if (number >= 500)
        {
            _logger.LogWarning("The queue dispatch service answered a server error ({Status}).", number);
            return (QueueDispatchCodes.Unavailable, true);
        }

        if (status is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return (QueueDispatchCodes.QueueNotFound, false);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                && code.GetString() is { } text && QueueDispatchCodes.All.Contains(text, StringComparer.Ordinal) && text != QueueDispatchCodes.Unavailable)
            {
                return (text, false);
            }
        }
        catch (JsonException)
        {
            // An answer that is not our JSON is not a code of ours.
        }

        return (QueueDispatchCodes.RequestInvalid, false);
    }
}
