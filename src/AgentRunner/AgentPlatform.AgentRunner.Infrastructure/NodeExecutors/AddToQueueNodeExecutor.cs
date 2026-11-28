// File: AddToQueueNodeExecutor.cs
// The "queue.add_item" node type ("Add to queue", build-queue-dispatch, brief D4): the dispatcher half of the dispatcher and performer pattern. In a For Each over the rows of a file, one
// step adds ONE item to a queue of the run's own project; a performer workflow (the Queue trigger) then runs once per item.
//
// BOUNDARIES (threat note queue-dispatch.md QD-C01..C06, C13, C18, C19):
//   - The Runner never writes queues.* tables. The step calls the Platform API (IQueueDispatchClient) as the agent-runner service principal; the server owns tenant, project, queue
//     ownership, caps, idempotency and audit. QueueId is PINNED on the step and is not bindable, and the server also checks it against the run's own promoted graph.
//   - Idempotency: the step key is "<nodeId>#<NodeVisitCount>". NodeVisitCount is recorded by the orchestrator in the activity input and increases on every visit of the node (every
//     For Each iteration, every loop-back), so each execution of the step has its own key, and an activity retry or a DTF replay of the SAME execution sends the SAME key (the server then
//     answers duplicate true instead of adding a second item). The key is built from orchestration state only: no clock, no new GUID.
//   - Row values arrive in Content as JSON VALUES (the orchestrator's single-pass mapping) and are stored as data; nothing here concatenates them into text.
//   - A refusal carries a stable code (QueueDispatchCodes) and its fixed text; no value, reference, batch id or response body is part of a failure or a log line. QUEUE_UNAVAILABLE is
//     the only Transient failure; every other refusal is Validation and never retried.
// OUTPUT: { itemId, duplicate, queueId, batchId, reference }. The summary says only that an item was added.
// Not an orchestrator type: it performs I/O, so it runs as an activity.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>Executes queue.add_item nodes.</summary>
public sealed class AddToQueueNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "queue.add_item";

    private readonly IQueueDispatchClient _client;

    /// <summary>Creates the executor.</summary>
    /// <param name="client">The Platform API client.</param>
    public AddToQueueNodeExecutor(IQueueDispatchClient client) => _client = client;

    /// <inheritdoc />
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read and check the options (QueueId, Content, Reference, BatchId); a problem is a Validation failure with its stable code.
    /// 2. Build the step key from the node id and the visit count, and check its grammar.
    /// 3. Call the Platform API; a code is a failure (Transient only for QUEUE_UNAVAILABLE), success is the added item's id and whether it was an exact replay.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var optionCode = AddToQueueNodeOptions.TryRead(context.Properties, out var options);
        if (optionCode is not null)
        {
            return Failure(context.NodeId, optionCode, transient: false);
        }

        var nodeKey = $"{context.NodeId}#{context.NodeVisitCount}";
        if (!QueueDispatchRules.TryParseNodeKey(nodeKey, out _))
        {
            return Failure(context.NodeId, QueueDispatchCodes.RequestInvalid, transient: false);
        }

        var answer = await _client.AddAsync(
            context.TenantId,
            context.RunId,
            new QueueDispatchAddRequest(options.QueueId, options.ContentJson, options.Reference, options.BatchId, nodeKey),
            cancellationToken).ConfigureAwait(false);
        if (answer.Code is not null || answer.ItemId is null)
        {
            return Failure(context.NodeId, answer.Code ?? QueueDispatchCodes.Unavailable, answer.Transient || answer.Code is null);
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
            answer.Duplicate ? "The queue item had already been added (replay); nothing was added again." : "Added one item to the queue.");
    }

    /// <summary>Builds the failure result: the code and its fixed text, with the code also in the output.</summary>
    private static NodeResult Failure(string nodeId, string code, bool transient) =>
        NodeResult.Failed(
            nodeId,
            transient ? NodeErrorCategory.Transient : NodeErrorCategory.Validation,
            $"{code}: {QueueDispatchCodes.FixedText(code)}",
            "{\"errorCode\":\"" + code + "\"}");
}
