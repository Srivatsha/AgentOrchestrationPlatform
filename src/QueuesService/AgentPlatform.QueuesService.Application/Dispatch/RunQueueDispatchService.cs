// File: RunQueueDispatchService.cs
// The service behind the two internal queue-dispatch routes (build-queue-dispatch; threat note queue-dispatch.md QD-C03, C04, C09, C16, C17). It owns the ORDER of the checks:
//   1. Scope (ONE helper for both routes, brief D1): the tenant is the validated token's; the run must exist for that tenant, be ACTIVE (status read fresh, QD-A08), have a project
//      (validated with the host's IRunProjectValidator, which wraps IProjectReader), and the queue must exist in the tenant with ProjectId equal to the run's. Membership is NOT the
//      question on this path (the caller is a service acting for a run, not a person), so IProjectAccessPolicy is deliberately not used.
//   2. The run's own PINNED graph must hold a step of the right type (queue.add_item / queue.read_items) whose pinned QueueId equals the request's (QD-A01 / QD-C04): the
//      "QueueId is not bindable" rule becomes a server-side fact, and a compromised Runner can only reach queues a promoted workflow of an active run already names.
//   3. Shape rules (QueueDispatchRules) and the caps, which the store enforces exactly under application locks (QD-A04).
// BULK ADD (AddBulkAsync, owner decision 2026-11-28): the same scope and graph checks, then ALL rows are validated before anything is written (the first bad row is named by number and
// rule, never by value), then the store inserts every row in ONE transaction, keyed per row "<nodeKey>/r<row>" so a retry or replay adds nothing twice. One audit record per call, counts only.
// Every refusal of steps 1 and 2 is the same QUEUE_NOT_FOUND result (the route answers one identical 404); the precise reason goes ONLY to the audit row (QD-C17). Audit: a granted add
// is written by the store's callback BEFORE the insert commits (an audit failure rolls the insert back: Unavailable); a granted read is written before the answer. Nothing here logs or
// audits content, a reference, a batch id or a result.

using System.Text.Json;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Dispatch;
using AgentPlatform.QueuesService.Domain.Enums;

namespace AgentPlatform.QueuesService.Application.Dispatch;

/// <summary>Implements <see cref="IRunQueueDispatchService"/>.</summary>
public sealed class RunQueueDispatchService : IRunQueueDispatchService
{
    /// <summary>The node type of the Add to queue step.</summary>
    public const string AddNodeType = "queue.add_item";

    /// <summary>The node type of the Read queue items step.</summary>
    public const string ReadNodeType = "queue.read_items";

    private readonly IRunQueueScopeReader _scope;
    private readonly IRunQueueDispatchStore _store;
    private readonly IRunProjectValidator _projects;
    private readonly IQueueDispatchAudit _audit;
    private readonly QueueDispatchOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<string, string>? _redact;

    /// <summary>Creates the service.</summary>
    /// <param name="scope">Loads the run and queue facts.</param>
    /// <param name="store">Inserts and reads under the caps.</param>
    /// <param name="projects">Confirms the run's project exists in the token's tenant (over IProjectReader; no membership question).</param>
    /// <param name="audit">Writes the audit records.</param>
    /// <param name="options">The caps.</param>
    /// <param name="time">The clock.</param>
    /// <param name="redactor">The secrets-only redaction filter (emails kept) applied to text reporting fields; failure text uses the full filter elsewhere (optional).</param>
    public RunQueueDispatchService(IRunQueueScopeReader scope, IRunQueueDispatchStore store, IRunProjectValidator projects, IQueueDispatchAudit audit, QueueDispatchOptions options, TimeProvider time, IQueueTextRedactor? redactor = null)
    {
        _redact = redactor is null ? null : redactor.Redact;
        _scope = scope;
        _store = store;
        _projects = projects;
        _audit = audit;
        _options = options;
        _time = time;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run the scope and graph checks; any refusal audits Denied with its precise reason and answers QUEUE_NOT_FOUND.
    /// 2. Validate the node key, reference, batch id and content; a refusal audits Denied with its code.
    /// 3. Hand the canonical content to the store with a callback that writes the required Granted audit record inside the transaction.
    /// 4. Audit a replay Granted (best effort) and every store refusal Denied (best effort).
    /// </remarks>
    public async Task<AddRunQueueItemResult> AddAsync(Guid tenantId, Guid runId, AddRunQueueItemRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var nodeKeyOk = QueueDispatchRules.TryParseNodeKey(request.NodeKey, out var nodeId);
        var facts = new DispatchAuditRecord(DispatchAuditKind.AddDenied, tenantId, null, null, runId, request.QueueId, null, nodeKeyOk ? nodeId : null, null);

        var scope = await _scope.LoadAsync(tenantId, runId, request.QueueId, cancellationToken).ConfigureAwait(false);
        var (refusal, projectId) = await CheckScopeAsync(scope, cancellationToken).ConfigureAwait(false);
        facts = facts with { ProjectId = projectId ?? scope?.ProjectId, WorkflowId = scope?.WorkflowId };
        if (refusal is null && !nodeKeyOk)
        {
            return await DenyAddAsync(facts, QueueDispatchCodes.RequestInvalid, QueueDispatchCodes.RequestInvalid, cancellationToken).ConfigureAwait(false);
        }

        if (refusal is null && !GraphNamesQueue(scope!, nodeId, AddNodeType, request.QueueId))
        {
            refusal = QueueDispatchCodes.ReasonNodeNotInGraph;
        }

        if (refusal is not null)
        {
            return await DenyAddAsync(facts, refusal, QueueDispatchCodes.QueueNotFound, cancellationToken).ConfigureAwait(false);
        }

        if ((request.Reference is not null && !QueueDispatchRules.IsSafeLabel(request.Reference, QueueDispatchRules.MaxReferenceLength))
            || (request.BatchId is not null && !QueueDispatchRules.IsSafeLabel(request.BatchId, QueueDispatchRules.MaxBatchIdLength)))
        {
            return await DenyAddAsync(facts, QueueDispatchCodes.RequestInvalid, QueueDispatchCodes.RequestInvalid, cancellationToken).ConfigureAwait(false);
        }

        var contentCode = QueueDispatchRules.ValidateContent(request.ContentJson, _options.MaxContentBytes, out var canonical);
        if (contentCode is not null)
        {
            return await DenyAddAsync(facts, contentCode, contentCode, cancellationToken).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var fieldCheck = QueueFieldRules.Validate(request.Fields, _redact);
        if (fieldCheck.Invalid)
        {
            return await DenyAddAsync(facts, QueueDispatchCodes.FieldInvalid, QueueDispatchCodes.FieldInvalid, cancellationToken, fieldCheck.FieldName).ConfigureAwait(false);
        }

        var metadata = QueueInputMetadata.Build(QueueInputMetadata.SourceWorkflow, runId, scope!.WorkflowVersionId, nodeId, request.BatchId, null, now, fieldCheck.Fields);
        if (metadata is null)
        {
            return await DenyAddAsync(facts, QueueDispatchCodes.FieldInvalid, QueueDispatchCodes.FieldInvalid, cancellationToken).ConfigureAwait(false);
        }

        var command = new StoreAddCommand(
            tenantId, request.QueueId, runId, request.NodeKey, canonical, request.Reference, request.BatchId,
            _options.MaxItemsPerRun, _options.MaxBacklog, _options.MaxDispatchDepth, now, metadata);

        StoreAddResult stored;
        try
        {
            stored = await _store.AddAsync(
                command,
                (itemId, token) => _audit.RecordAsync(facts with { Kind = DispatchAuditKind.AddGranted, ItemId = itemId }, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stored = new StoreAddResult(QueueDispatchCodes.Unavailable, null, false);
        }

        if (stored.Code is not null)
        {
            // An Unavailable answer may be an audit failure or a database failure: either way nothing was added, and a Denied row is best effort.
            return await DenyAddAsync(facts with { ItemId = stored.ItemId }, stored.Code, stored.Code, cancellationToken).ConfigureAwait(false);
        }

        if (stored.Duplicate)
        {
            await _audit.RecordAsync(facts with { Kind = DispatchAuditKind.AddDuplicate, ItemId = stored.ItemId }, cancellationToken).ConfigureAwait(false);
        }

        return new AddRunQueueItemResult(null, stored.ItemId, stored.Duplicate);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run the scope and graph checks as the single add does (the step must be a queue.add_item step of the run's pinned graph that names this queue); any refusal audits Denied and
    ///    answers QUEUE_NOT_FOUND.
    /// 2. Validate EVERYTHING before writing: the node key (also short enough for the row suffix), 1 to MaxItemsPerRun rows, the batch id, the shared reporting fields, then each row in order
    ///    (unique non-negative row number, reference, content as an object within 64 KB, its own fields merged over the shared ones within 30 fields and the 8 KB metadata cap). The first
    ///    failing row is refused naming the row number and the rule, never a value.
    /// 3. Hand the validated rows to the store, which inserts them all in ONE transaction under the run and queue locks, with a callback that writes the single required Granted audit record
    ///    (counts only) before the commit.
    /// 4. Audit a replay (best effort) and every store refusal Denied.
    /// </remarks>
    public async Task<AddBulkQueueItemsResult> AddBulkAsync(Guid tenantId, Guid runId, AddBulkQueueItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rowCount = request.Rows?.Count ?? 0;
        var nodeKeyOk = QueueDispatchRules.TryParseNodeKey(request.NodeKey, out var nodeId);
        var facts = new DispatchAuditRecord(DispatchAuditKind.AddDenied, tenantId, null, null, runId, request.QueueId, null, nodeKeyOk ? nodeId : null, null, Rows: rowCount);

        var scope = await _scope.LoadAsync(tenantId, runId, request.QueueId, cancellationToken).ConfigureAwait(false);
        var (refusal, projectId) = await CheckScopeAsync(scope, cancellationToken).ConfigureAwait(false);
        facts = facts with { ProjectId = projectId ?? scope?.ProjectId, WorkflowId = scope?.WorkflowId };
        if (refusal is null && !nodeKeyOk)
        {
            return await DenyBulkAsync(facts, rowCount, QueueDispatchCodes.RequestInvalid, AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RequestInvalid), cancellationToken).ConfigureAwait(false);
        }

        if (refusal is null && !GraphNamesQueue(scope!, nodeId, AddNodeType, request.QueueId))
        {
            refusal = QueueDispatchCodes.ReasonNodeNotInGraph;
        }

        if (refusal is not null)
        {
            return await DenyBulkAsync(facts, rowCount, refusal, AddBulkQueueItemsResult.Refused(QueueDispatchCodes.QueueNotFound), cancellationToken).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var validated = ValidateBulk(request, scope!, runId, nodeId, now, out var command, tenantId);
        if (validated is not null)
        {
            return await DenyBulkAsync(facts, rowCount, validated.Code!, validated, cancellationToken).ConfigureAwait(false);
        }

        StoreBulkResult stored;
        try
        {
            stored = await _store.AddBulkAsync(
                command!,
                (result, token) => _audit.RecordAsync(facts with { Kind = DispatchAuditKind.BulkAddGranted, Count = result.Added, Skipped = result.Skipped, Rows = rowCount }, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stored = new StoreBulkResult(QueueDispatchCodes.Unavailable, 0, 0, false, Array.Empty<Guid>());
        }

        if (stored.Code is not null)
        {
            return await DenyBulkAsync(facts, rowCount, stored.Code, AddBulkQueueItemsResult.Refused(stored.Code), cancellationToken).ConfigureAwait(false);
        }

        if (stored.Duplicate)
        {
            await _audit.RecordAsync(facts with { Kind = DispatchAuditKind.BulkAddDuplicate, Count = stored.Added, Skipped = stored.Skipped, Rows = rowCount }, cancellationToken).ConfigureAwait(false);
        }

        return new AddBulkQueueItemsResult(null, stored.Added, stored.Skipped, stored.Duplicate, stored.ItemIds);
    }

    /// <summary>Validates a whole bulk request and builds the store command; returns the refusal of the first problem, or null when every row is valid.</summary>
    /// <param name="request">The request.</param>
    /// <param name="scope">The loaded scope (for the pinned workflow version).</param>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The step's node id.</param>
    /// <param name="now">The server clock.</param>
    /// <param name="command">The store command when valid.</param>
    /// <param name="tenantId">The token's tenant.</param>
    /// <returns>A refusal naming the row and rule (never a value), or null.</returns>
    private AddBulkQueueItemsResult? ValidateBulk(AddBulkQueueItemsRequest request, RunQueueScope scope, Guid runId, string nodeId, DateTime now, out StoreBulkCommand? command, Guid tenantId)
    {
        command = null;
        var rows = request.Rows;
        if (rows is null || rows.Count == 0)
        {
            return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RowInvalid, null, "empty");
        }

        if (rows.Count > _options.MaxItemsPerRun)
        {
            return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RowInvalid, null, "too_many_rows");
        }

        // The row key is "<nodeKey>/r<row>": it must fit the 300 character column.
        if (request.NodeKey.Length > QueueDispatchRules.MaxNodeKeyLength - QueueDispatchRules.RowKeySuffixReserve
            || (request.BatchId is not null && !QueueDispatchRules.IsSafeLabel(request.BatchId, QueueDispatchRules.MaxBatchIdLength)))
        {
            return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RequestInvalid);
        }

        var shared = QueueFieldRules.Validate(request.ReportingFields, _redact);
        if (shared.Invalid)
        {
            return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.FieldInvalid, null, null, shared.FieldName);
        }

        var seenRows = new HashSet<int>();
        var storeRows = new List<StoreBulkRow>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Row < 0 || !seenRows.Add(row.Row))
            {
                return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RowInvalid, row.Row, "row");
            }

            if (row.Reference is not null && !QueueDispatchRules.IsSafeLabel(row.Reference, QueueDispatchRules.MaxReferenceLength))
            {
                return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RowInvalid, row.Row, "reference");
            }

            var contentCode = QueueDispatchRules.ValidateContent(row.ContentJson, _options.MaxContentBytes, out var canonical);
            if (contentCode is not null)
            {
                return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.RowInvalid, row.Row, contentCode == QueueDispatchCodes.ContentTooLarge ? "content_too_large" : "content");
            }

            var own = QueueFieldRules.Validate(row.Fields, _redact);
            if (own.Invalid)
            {
                return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.FieldInvalid, row.Row, null, own.FieldName);
            }

            var merged = MergeFields(shared.Fields, own.Fields);
            if (merged.Count > QueueFieldRules.MaxFields)
            {
                return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.FieldInvalid, row.Row);
            }

            var metadata = QueueInputMetadata.Build(QueueInputMetadata.SourceWorkflow, runId, scope.WorkflowVersionId, nodeId, request.BatchId, row.Row, now, merged);
            if (metadata is null)
            {
                return AddBulkQueueItemsResult.Refused(QueueDispatchCodes.FieldInvalid, row.Row);
            }

            storeRows.Add(new StoreBulkRow(row.Row, QueueDispatchRules.BulkRowKey(request.NodeKey, row.Row), canonical, row.Reference, metadata));
        }

        storeRows.Sort((a, b) => a.Row.CompareTo(b.Row));
        command = new StoreBulkCommand(tenantId, request.QueueId, runId, request.NodeKey, request.BatchId, request.SkipDuplicates, storeRows,
            _options.MaxItemsPerRun, _options.MaxBacklog, _options.MaxDispatchDepth, now);
        return null;
    }

    /// <summary>Merges the call's shared fields with a row's own: a row's field replaces a shared one of the same name.</summary>
    private static List<KeyValuePair<string, JsonElement>> MergeFields(IReadOnlyList<KeyValuePair<string, JsonElement>> shared, IReadOnlyList<KeyValuePair<string, JsonElement>> own)
    {
        var merged = new List<KeyValuePair<string, JsonElement>>(shared.Count + own.Count);
        foreach (var pair in shared)
        {
            if (!own.Any(o => string.Equals(o.Key, pair.Key, StringComparison.OrdinalIgnoreCase)))
            {
                merged.Add(pair);
            }
        }

        merged.AddRange(own);
        return merged;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run the scope and graph checks (read step type, the body's node id); any refusal audits Denied and answers QUEUE_NOT_FOUND.
    /// 2. Validate the filter: status name, batch id text, date order, MaxItems within the cap.
    /// 3. Select MaxItems + 1 rows (read only); keep MaxItems and remember whether more matched.
    /// 4. Map each row (status name, parsed result, optional content); refuse an answer over the size cap rather than cut it short.
    /// 5. Write the required Granted audit record (counts and flags only) before returning.
    /// </remarks>
    public async Task<ReadRunQueueItemsResult> ReadAsync(Guid tenantId, Guid runId, ReadRunQueueItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var facts = new DispatchAuditRecord(DispatchAuditKind.ReadDenied, tenantId, null, null, runId, request.QueueId, null, SafeNodeId(request.NodeId), null);

        var scope = await _scope.LoadAsync(tenantId, runId, request.QueueId, cancellationToken).ConfigureAwait(false);
        var (refusal, projectId) = await CheckScopeAsync(scope, cancellationToken).ConfigureAwait(false);
        facts = facts with { ProjectId = projectId ?? scope?.ProjectId, WorkflowId = scope?.WorkflowId };
        if (refusal is null && (facts.NodeId is null || !GraphNamesQueue(scope!, facts.NodeId, ReadNodeType, request.QueueId)))
        {
            refusal = QueueDispatchCodes.ReasonNodeNotInGraph;
        }

        if (refusal is not null)
        {
            await _audit.RecordAsync(facts with { ReasonCode = refusal }, cancellationToken).ConfigureAwait(false);
            return new ReadRunQueueItemsResult(QueueDispatchCodes.QueueNotFound, Array.Empty<RunQueueItemView>(), false);
        }

        if (!TryReadFilter(request, out var statusId))
        {
            await _audit.RecordAsync(facts with { ReasonCode = QueueDispatchCodes.RequestInvalid }, cancellationToken).ConfigureAwait(false);
            return new ReadRunQueueItemsResult(QueueDispatchCodes.RequestInvalid, Array.Empty<RunQueueItemView>(), false);
        }

        var rows = await _store.ReadAsync(
            new StoreReadQuery(tenantId, request.QueueId, statusId, request.BatchId, request.CreatedFrom, request.CreatedTo, request.MaxItems + 1, request.IncludeContent),
            cancellationToken).ConfigureAwait(false);
        var hasMore = rows.Count > request.MaxItems;
        var items = rows.Take(request.MaxItems).Select(r => ToView(r, request.IncludeContent)).ToList();

        if (JsonSerializer.SerializeToUtf8Bytes(items).Length > _options.MaxReadResponseBytes)
        {
            await _audit.RecordAsync(facts with { ReasonCode = QueueDispatchCodes.ReadTooLarge }, cancellationToken).ConfigureAwait(false);
            return new ReadRunQueueItemsResult(QueueDispatchCodes.ReadTooLarge, Array.Empty<RunQueueItemView>(), false);
        }

        try
        {
            await _audit.RecordAsync(
                facts with
                {
                    Kind = DispatchAuditKind.ReadGranted,
                    Count = items.Count,
                    Truncated = hasMore,
                    IncludeContent = request.IncludeContent,
                    StatusFilter = request.Status ?? "Any",
                    HasBatchFilter = request.BatchId is not null,
                    HasDateFilter = request.CreatedFrom is not null || request.CreatedTo is not null,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ReadRunQueueItemsResult(QueueDispatchCodes.Unavailable, Array.Empty<RunQueueItemView>(), false);
        }

        return new ReadRunQueueItemsResult(null, items, hasMore);
    }

    /// <summary>Applies the scope rules shared by both routes; returns the first refusal reason (an audit reason code), or null when the run may use the queue.</summary>
    private async Task<(string? Refusal, Guid? ProjectId)> CheckScopeAsync(RunQueueScope? scope, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        if (scope is null)
        {
            return (QueueDispatchCodes.ReasonRunNotFound, null);
        }

        if (!scope.RunActive)
        {
            return (QueueDispatchCodes.ReasonRunNotActive, scope.ProjectId);
        }

        if (scope.ProjectId is not { } projectId || !await _projects.ProjectExistsAsync(projectId).ConfigureAwait(false))
        {
            return (QueueDispatchCodes.ReasonRunNoProject, scope.ProjectId);
        }

        if (!scope.QueueExists)
        {
            return (QueueDispatchCodes.QueueNotFound, projectId);
        }

        if (scope.QueueProjectId != projectId)
        {
            return (QueueDispatchCodes.ReasonQueueOtherProject, projectId);
        }

        return (null, projectId);
    }

    /// <summary>True when the pinned graph has a step of this type with this id whose pinned QueueId is the requested queue.</summary>
    private static bool GraphNamesQueue(RunQueueScope scope, string nodeId, string nodeType, Guid queueId) =>
        scope.Nodes.Any(n => string.Equals(n.NodeId, nodeId, StringComparison.Ordinal)
            && string.Equals(n.NodeType, nodeType, StringComparison.Ordinal)
            && Guid.TryParse(n.QueueIdText, out var pinned)
            && pinned == queueId);

    /// <summary>Audits a refusal Denied (best effort, inside the audit adapter) and builds the answer.</summary>
    private async Task<AddRunQueueItemResult> DenyAddAsync(DispatchAuditRecord facts, string reason, string answerCode, CancellationToken cancellationToken, string? field = null)
    {
        await _audit.RecordAsync(facts with { Kind = DispatchAuditKind.AddDenied, ReasonCode = reason }, cancellationToken).ConfigureAwait(false);
        return new AddRunQueueItemResult(answerCode, null, false, field);
    }

    /// <summary>Audits a bulk refusal Denied (best effort, with the requested row count) and builds the answer.</summary>
    private async Task<AddBulkQueueItemsResult> DenyBulkAsync(DispatchAuditRecord facts, int rows, string reason, AddBulkQueueItemsResult answer, CancellationToken cancellationToken)
    {
        await _audit.RecordAsync(facts with { Kind = DispatchAuditKind.AddDenied, ReasonCode = reason, Rows = rows }, cancellationToken).ConfigureAwait(false);
        return answer;
    }

    /// <summary>The node id when it is a plain token, else null (so a hostile id is never audited).</summary>
    private static string? SafeNodeId(string? nodeId) =>
        QueueDispatchRules.TryParseNodeKey(nodeId, out var id) && !string.IsNullOrEmpty(nodeId) && !nodeId.Contains('#', StringComparison.Ordinal) ? id : null;

    /// <summary>Validates the read filter and resolves the status name to its id (null for any).</summary>
    private bool TryReadFilter(ReadRunQueueItemsRequest request, out byte? statusId)
    {
        statusId = null;
        if (request.MaxItems < 1 || request.MaxItems > _options.MaxReadItems)
        {
            return false;
        }

        if (request.Status is not null)
        {
            if (!Enum.TryParse<QueueItemStatus>(request.Status, ignoreCase: false, out var status) || !Enum.IsDefined(status))
            {
                return false;
            }

            statusId = status.ToStatusId();
        }

        if (request.BatchId is not null && !QueueDispatchRules.IsSafeLabel(request.BatchId, QueueDispatchRules.MaxBatchIdLength))
        {
            return false;
        }

        return request.CreatedFrom is null || request.CreatedTo is null || request.CreatedFrom <= request.CreatedTo;
    }

    /// <summary>Maps a stored row to the view; the result is the declared result inside OutputData, never anything else. Fields, outcome, category, reason, message, source and the adding run come from the three JSON columns through QueueItemProjection (nothing is invented; an unreadable column gives nulls).</summary>
    private static RunQueueItemView ToView(StoredQueueItemRow row, bool includeContent)
    {
        JsonElement? result = null;
        string? resultError = null;
        if (!string.IsNullOrWhiteSpace(row.OutputData))
        {
            try
            {
                using var document = JsonDocument.Parse(row.OutputData);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (document.RootElement.TryGetProperty("result", out var found) && found.ValueKind == JsonValueKind.Object)
                    {
                        result = found.Clone();
                    }

                    if (document.RootElement.TryGetProperty("resultError", out var error) && error.ValueKind == JsonValueKind.String)
                    {
                        resultError = error.GetString();
                    }
                }
            }
            catch (JsonException)
            {
                result = null;
            }
        }

        JsonElement? content = null;
        if (includeContent)
        {
            try
            {
                using var document = JsonDocument.Parse(row.SpecificContent);
                content = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                using var asString = JsonDocument.Parse(JsonSerializer.Serialize(row.SpecificContent));
                content = asString.RootElement.Clone();
            }
        }

        var pieces = QueueItemProjection.Read(row.InputMetadata, row.AttemptsData, row.OutputData, null);
        string? outcome = null;
        if (pieces.Output is { ValueKind: JsonValueKind.Object } output && output.TryGetProperty("outcome", out var outcomeElement) && outcomeElement.ValueKind == JsonValueKind.String)
        {
            outcome = outcomeElement.GetString();
        }

        JsonElement? inputFields = null;
        if (pieces.InputMetadata is { ValueKind: JsonValueKind.Object } meta && meta.TryGetProperty("fields", out var metaFields) && metaFields.ValueKind == JsonValueKind.Object)
        {
            inputFields = metaFields.Clone();
        }

        return new RunQueueItemView(
            row.ItemId,
            row.Reference,
            row.BatchId,
            QueueItemStatusExtensions.ParseStatusId(row.StatusId).ToString(),
            row.RetryCount,
            DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
            row.StartedAt is { } started ? DateTime.SpecifyKind(started, DateTimeKind.Utc) : null,
            row.EndedAt is { } ended ? DateTime.SpecifyKind(ended, DateTimeKind.Utc) : null,
            row.ExceptionMessage,
            result,
            resultError,
            content,
            pieces.Fields,
            outcome,
            pieces.Category,
            pieces.ReasonCode,
            pieces.ErrorMessage,
            pieces.AddedBy.Source,
            pieces.AddedBy.RunId,
            inputFields);
    }
}
