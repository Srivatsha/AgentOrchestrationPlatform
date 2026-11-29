// File: AddToQueueNodeExecutor.cs
// The "queue.add_item" node type ("Add to work queue", build-queue-dispatch, brief D4 and the owner decisions of 2026-11-28): the dispatcher half of the dispatcher and performer pattern.
// It adds items to a work queue of the run's own project: ONE item per execution (Mode single, inside a For Each over the rows of a file) or ONE item per row of a list in one call (Mode bulk);
// a performer workflow (the Queue trigger) then runs once per item.
//
// BOUNDARIES (threat note queue-dispatch.md QD-C01..C06, C13, C18, C19):
//   - The Runner never writes queues.* tables. The step calls the Platform API (IQueueDispatchClient) as the agent-runner service principal; the server owns tenant, project, queue
//     ownership, caps, idempotency and audit. QueueId is PINNED on the step and is not bindable, and the server also checks it against the run's own promoted graph.
//   - Idempotency: the step key is "<nodeId>#<NodeVisitCount>". NodeVisitCount is recorded by the orchestrator in the activity input and increases on every visit of the node (every
//     For Each iteration, every loop-back), so each execution of the step has its own key, and an activity retry or a DTF replay of the SAME execution sends the SAME key (the server then
//     answers duplicate true instead of adding a second item). In bulk mode the server derives each row's key from the step key and the row position, so a replay of the same call adds nothing.
//     The key is built from orchestration state only: no clock, no new GUID.
//   - Row values arrive in Content as JSON VALUES (the orchestrator's single-pass mapping) and are stored as data; nothing here concatenates them into text.
//   - A refusal carries a stable code and its fixed text (QueueNodeFailure); no value, reference, batch id or response body is part of a failure or a log line. QUEUE_UNAVAILABLE is
//     the only Transient failure; every other refusal is Validation and never retried.
// REPORTING FIELDS (both modes): an optional typed list (<= 30) stored with the item (InputMetadata.fields). They are type-checked in the Runner first with the queue service's own rules; a wrong
// type fails the step naming the FIELD (and the row in bulk), never the value; text values pass the shared run-text redaction here and again on the server.
// BULK (Mode bulk): Rows is a binding to a list; the orchestrator (NodeBindings, through QueueBulkBinding) evaluates Content, Reference and the fields for EVERY row with {{item.X}} bound to the row
// and {{item._row}} its row number, exactly like a For Each, and stores the answer under BulkItemsResolved. This executor checks every row (content object and size, reference, field types) BEFORE
// the one call, so a bad row fails the step with "Bulk: row 37 has no value for ... Nothing was added." and nothing is sent. The call is all or nothing.
// OUTPUT single: { itemId, duplicate, queueId, batchId, reference }. OUTPUT bulk: { added, skipped, itemIds, duplicate, queueId, batchId }.
// Not an orchestrator type: it performs I/O, so it runs as an activity.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>Executes queue.add_item nodes.</summary>
public sealed class AddToQueueNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "queue.add_item";

    private readonly IQueueDispatchClient _client;
    private readonly Func<string, string>? _redact;

    /// <summary>Creates the executor.</summary>
    /// <param name="client">The Platform API client.</param>
    /// <param name="redaction">The full run-text redaction filter; used for reporting field text only when no secrets-only filter is supplied (fail-safe fallback), or null for none.</param>
    /// <param name="dataRedaction">The secrets-only filter for queue item data (emails are kept, secrets masked); preferred over <paramref name="redaction"/> for reporting field text. The server redacts again with the same kind of filter.</param>
    /// <remarks>Steps: the reporting-field redactor is the secrets-only filter when present, else the full filter, else none.</remarks>
    public AddToQueueNodeExecutor(IQueueDispatchClient client, IRedactionFilter? redaction = null, ISecretsOnlyRedactionFilter? dataRedaction = null)
    {
        _client = client;
        IRedactionFilter? effective = dataRedaction ?? redaction;
        _redact = effective is null ? null : effective.Redact;
    }

    /// <inheritdoc />
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read and check the options (QueueId, Mode, and for single mode Content, Reference, BatchId); a problem is a Validation failure with its stable code.
    /// 2. Build the step key from the node id and the visit count, and check its grammar.
    /// 3. Single: type-check the reporting fields, make one add call. Bulk: take the evaluated rows, check every row, make one bulk call.
    /// 4. A code is a failure (Transient only for QUEUE_UNAVAILABLE); success is the added item (or items) and whether it was an exact replay.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var optionCode = AddToQueueNodeOptions.TryRead(context.Properties, out var options);
        if (optionCode is not null)
        {
            return QueueNodeFailure.Of(context.NodeId, optionCode, transient: false);
        }

        var nodeKey = $"{context.NodeId}#{context.NodeVisitCount}";
        if (!QueueDispatchRules.TryParseNodeKey(nodeKey, out _))
        {
            return QueueNodeFailure.Of(context.NodeId, QueueDispatchCodes.RequestInvalid, transient: false);
        }

        return options.IsBulk
            ? await ExecuteBulkAsync(context, options, nodeKey, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleAsync(context, options, nodeKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds one item (Mode single).</summary>
    private async Task<NodeResult> ExecuteSingleAsync(NodeContext context, AddToQueueNodeOptions options, string nodeKey, CancellationToken cancellationToken)
    {
        if (!QueueFieldsPayload.TryGetResolved(context.Properties, out var resolvedList, out var unresolvedField))
        {
            return QueueNodeFailure.Of(context.NodeId, QueueDispatchCodes.FieldInvalid, transient: false, null, unresolvedField, null, null);
        }

        if (!QueueFieldsPayload.TryBuild(resolvedList, _redact, out var fieldsJson, out _, out var badField))
        {
            return QueueNodeFailure.Of(context.NodeId, QueueDispatchCodes.FieldInvalid, transient: false, null, badField, null, null);
        }

        var answer = await _client.AddAsync(
            context.TenantId,
            context.RunId,
            new QueueDispatchAddRequest(options.QueueId, options.ContentJson, options.Reference, options.BatchId, nodeKey, fieldsJson),
            cancellationToken).ConfigureAwait(false);
        if (answer.Code is not null || answer.ItemId is null)
        {
            return QueueNodeFailure.Of(context.NodeId, answer.Code ?? QueueDispatchCodes.Unavailable, answer.Transient || answer.Code is null);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("itemId", answer.ItemId.Value);
            writer.WriteBoolean("duplicate", answer.Duplicate);
            writer.WriteString("queueId", options.QueueId);
            if (options.BatchId is null)
            {
                writer.WriteNull("batchId");
            }
            else
            {
                writer.WriteString("batchId", options.BatchId);
            }

            if (options.Reference is null)
            {
                writer.WriteNull("reference");
            }
            else
            {
                writer.WriteString("reference", options.Reference);
            }

            writer.WriteEndObject();
        }

        return NodeResult.Succeeded(
            context.NodeId,
            System.Text.Encoding.UTF8.GetString(stream.ToArray()),
            answer.Duplicate ? "The work queue item had already been added (replay); nothing was added again." : "Added one item to the work queue.");
    }

    /// <summary>Adds one item per row (Mode bulk), all or nothing.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Take the evaluated rows the orchestrator stored (BulkItemsResolved); without it (nothing in the step held a binding) evaluate the literal step with an empty scope.
    /// 2. A refusal recorded there (no rows, too many, a row without a value) becomes the step's failure with its fixed text.
    /// 3. Check every row: content is a JSON object within the size rule, the reference passes the label rule, the fields pass the type rules (the first wrong one names row and field).
    /// 4. One call with every row; map the answer (a row or field refusal from the server keeps its row and field name).
    /// </remarks>
    private async Task<NodeResult> ExecuteBulkAsync(NodeContext context, AddToQueueNodeOptions options, string nodeKey, CancellationToken cancellationToken)
    {
        var resolvedText = context.Properties.TryGetValue(QueueBulkBinding.BulkResolvedKey, out var stored) && !string.IsNullOrWhiteSpace(stored)
            ? stored
            : QueueBulkBinding.Resolve(context.Properties, new BindingScope(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null));

        var items = new List<QueueDispatchBulkItem>();
        try
        {
            using var document = JsonDocument.Parse(resolvedText);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : QueueDispatchCodes.RequestInvalid;
                int? row = error.TryGetProperty("row", out var r) && r.TryGetInt32(out var rowNumber) ? rowNumber : null;
                var field = error.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
                var rule = error.TryGetProperty("rule", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                (int, int)? counts = error.TryGetProperty("rows", out var rowsElement) && rowsElement.TryGetInt32(out var rows) && error.TryGetProperty("max", out var maxElement) && maxElement.TryGetInt32(out var max) ? (rows, max) : null;
                return QueueNodeFailure.Of(context.NodeId, code, transient: false, row, field, rule, counts);
            }

            if (!root.TryGetProperty("items", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            {
                return QueueNodeFailure.Of(context.NodeId, QueueBulkBinding.RowsMissing, transient: false);
            }

            if (array.GetArrayLength() > options.MaxRows)
            {
                return QueueNodeFailure.Of(context.NodeId, QueueBulkBinding.TooManyRows, transient: false, null, null, null, (array.GetArrayLength(), options.MaxRows));
            }

            var seenRows = new HashSet<int>();
            foreach (var item in array.EnumerateArray())
            {
                var rowNumber = item.GetProperty("row").GetInt32();
                if (rowNumber < 1 || !seenRows.Add(rowNumber))
                {
                    return QueueNodeFailure.Of(context.NodeId, QueueBulkBinding.RowInvalid, transient: false, rowNumber, null, "row", null);
                }

                var contentCode = QueueDispatchRules.ValidateContent(item.GetProperty("content").GetRawText(), QueueDispatchRules.DefaultMaxContentBytes, out var canonical);
                if (contentCode is not null)
                {
                    return QueueNodeFailure.Of(context.NodeId, QueueBulkBinding.RowInvalid, transient: false, rowNumber, null, contentCode == QueueDispatchCodes.ContentTooLarge ? "content_too_large" : "content", null);
                }

                string? reference = null;
                if (item.TryGetProperty("reference", out var referenceElement) && referenceElement.ValueKind == JsonValueKind.String && referenceElement.GetString() is { } referenceText)
                {
                    if (!QueueDispatchRules.IsSafeLabel(referenceText, QueueDispatchRules.MaxReferenceLength))
                    {
                        return QueueNodeFailure.Of(context.NodeId, QueueBulkBinding.RowInvalid, transient: false, rowNumber, null, "reference", null);
                    }

                    reference = referenceText;
                }

                var fieldsList = item.TryGetProperty("fields", out var fieldsElement) ? fieldsElement.GetRawText() : "[]";
                if (!QueueFieldsPayload.TryBuild(fieldsList, _redact, out var fieldsJson, out _, out var badField))
                {
                    return QueueNodeFailure.Of(context.NodeId, QueueBulkBinding.FieldInvalid, transient: false, rowNumber, badField, null, null);
                }

                items.Add(new QueueDispatchBulkItem(rowNumber, canonical, reference, fieldsJson ?? "[]"));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // An evaluated-rows text that is not our shape is a defect, never a value: one stable code.
            return QueueNodeFailure.Of(context.NodeId, QueueDispatchCodes.RequestInvalid, transient: false);
        }

        var answer = await _client.AddBulkAsync(
            context.TenantId,
            context.RunId,
            new QueueDispatchBulkRequest(options.QueueId, nodeKey, options.BatchId, options.OnDuplicate, items),
            cancellationToken).ConfigureAwait(false);
        if (answer.Code is not null)
        {
            return QueueNodeFailure.Of(
                context.NodeId,
                answer.Code,
                answer.Transient,
                answer.Row,
                answer.Field,
                answer.Code == QueueDispatchCodes.ReferenceExists && answer.Row is null ? "bulk" : answer.Rule,
                null);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("added", answer.Added);
            writer.WriteNumber("skipped", answer.Skipped);
            writer.WritePropertyName("itemIds");
            writer.WriteStartArray();
            foreach (var id in answer.ItemIds)
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();
            writer.WriteBoolean("duplicate", answer.Duplicate);
            writer.WriteString("queueId", options.QueueId);
            if (options.BatchId is null)
            {
                writer.WriteNull("batchId");
            }
            else
            {
                writer.WriteString("batchId", options.BatchId);
            }

            writer.WriteEndObject();
        }

        var summary = answer.Duplicate
            ? "The work queue rows had already been added (replay); nothing was added again."
            : $"Added {answer.Added} item(s) to the work queue, skipped {answer.Skipped}.";
        return NodeResult.Succeeded(context.NodeId, System.Text.Encoding.UTF8.GetString(stream.ToArray()), summary);
    }
}
