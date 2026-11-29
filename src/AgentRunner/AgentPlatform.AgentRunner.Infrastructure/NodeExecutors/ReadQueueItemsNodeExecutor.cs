// File: ReadQueueItemsNodeExecutor.cs
// The "queue.read_items" node type ("Read work queue items", build-queue-dispatch, brief D5): the summary half of the dispatcher, performer and summary pattern. A scheduled workflow reads the
// items of a queue of its own project (filtered by status, batch id and creation time) so a later step can build a report. STRICTLY read only: it never claims or changes an item.
//
// BOUNDARIES (threat note QD-C16, C18, C19): the call goes through IQueueDispatchClient to the Platform API (the Runner never reads queues.* tables); QueueId is pinned and not
// bindable, and the server checks it against the run's own promoted graph (the request carries this node's id). IncludeContent defaults to false.
//   - SinceHours (1 to 720) is an alternative to CreatedFrom for scheduled summaries: this step turns it into an absolute lower bound when it runs. The two cannot be combined.
//   - MaxItems (1 to 500, default 100): when more items match, IfMoreItems fail stops with QUEUE_READ_TOO_MANY (nothing is cut short silently) and takeFirst keeps the first MaxItems
//     and sets truncated to true. An output over 256 KiB fails with QUEUE_READ_TOO_LARGE rather than being cut.
//   - The result is DATA from other runs and from files and emails: the output says untrusted true, like Read table, and a For Each can loop over items (Path = items).
// OUTPUT: { untrusted:true, count, truncated, items:[{ itemId, reference, batchId, status, retryCount, createdAt, startedAt, endedAt, error, result, resultError?, content?, fields, outcome, category,
// reasonCode, errorMessage, source, addedByRunId, inputFields }] }: the item shape follows the three JSON columns (OutputData, AttemptsData, InputMetadata) through the server read route.
// Failures carry a stable code and its fixed text; QUEUE_UNAVAILABLE is the only Transient one.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text;
using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>Executes queue.read_items nodes.</summary>
public sealed class ReadQueueItemsNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "queue.read_items";

    /// <summary>Largest step output in UTF-8 bytes.</summary>
    public const int MaxOutputBytes = 256 * 1024;

    private readonly IQueueDispatchClient _client;
    private readonly TimeProvider _time;

    /// <summary>Creates the executor.</summary>
    /// <param name="client">The Platform API client.</param>
    /// <param name="time">The clock used to turn SinceHours into a lower bound (an activity may read the clock; it is never replayed).</param>
    public ReadQueueItemsNodeExecutor(IQueueDispatchClient client, TimeProvider? time = null)
    {
        _client = client;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read and check the options; a problem is a Validation failure with its stable code.
    /// 2. Turn SinceHours into CreatedFrom (now minus the hours).
    /// 3. Call the Platform API read route (with this node's id); a code is a failure.
    /// 4. More items than MaxItems: fail with QUEUE_READ_TOO_MANY, or keep the first MaxItems and set truncated.
    /// 5. Build the output and refuse one over 256 KiB.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var optionCode = ReadQueueItemsNodeOptions.TryRead(context.Properties, out var options);
        if (optionCode is not null)
        {
            return Failure(context.NodeId, optionCode, transient: false);
        }

        var from = options.CreatedFrom ?? (options.SinceHours is { } hours ? _time.GetUtcNow().UtcDateTime.AddHours(-hours) : null);
        var answer = await _client.ReadAsync(
            context.TenantId,
            context.RunId,
            new QueueDispatchReadRequest(options.QueueId, context.NodeId, options.Status, options.BatchId, from, options.CreatedTo, options.MaxItems, options.IncludeContent),
            cancellationToken).ConfigureAwait(false);
        if (answer.Code is not null || answer.ItemsJson is null)
        {
            return Failure(context.NodeId, answer.Code ?? QueueDispatchCodes.Unavailable, answer.Transient || answer.Code is null);
        }

        if (answer.HasMore && !options.TakeFirst)
        {
            return Failure(context.NodeId, QueueDispatchCodes.ReadTooMany, transient: false);
        }

        using var items = JsonDocument.Parse(answer.ItemsJson);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("untrusted", true);
            writer.WriteNumber("count", items.RootElement.GetArrayLength());
            writer.WriteBoolean("truncated", answer.HasMore && options.TakeFirst);
            writer.WritePropertyName("items");
            items.RootElement.WriteTo(writer);
            writer.WriteEndObject();
        }

        if (stream.Length > MaxOutputBytes)
        {
            return Failure(context.NodeId, QueueDispatchCodes.ReadTooLarge, transient: false);
        }

        return NodeResult.Succeeded(context.NodeId, Encoding.UTF8.GetString(stream.ToArray()), $"Read {items.RootElement.GetArrayLength()} work queue item(s).");
    }

    /// <summary>Builds the failure result: the code and its fixed text, with the code also in the output.</summary>
    private static NodeResult Failure(string nodeId, string code, bool transient) =>
        NodeResult.Failed(
            nodeId,
            transient ? NodeErrorCategory.Transient : NodeErrorCategory.Validation,
            $"{code}: {QueueDispatchCodes.FixedText(code)}",
            "{\"errorCode\":\"" + code + "\"}");
}
