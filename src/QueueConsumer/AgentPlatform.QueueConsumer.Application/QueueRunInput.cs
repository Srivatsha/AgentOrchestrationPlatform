// File: QueueRunInput.cs
// Builds the input document of the run started for a queue item (build-queue-consumer, threat note QC1 and QC2). The shape is the contract the help page documents:
//
//   { "item":    { "id": "<item guid>", "queueId": "<queue guid>", "reference": "<reference or null>", "attempt": 1,
//                  "source": "run" | "other", "addedByRunId": "<guid or null>", "batchId": "<text or null>" },
//     "payload": <the item's SpecificContent as a JSON value> }
//
// The payload is DATA: it is parsed and written back as a JSON value under "payload", never concatenated into text, a template or a prompt, so nothing in it can add a
// sibling key (a payload containing "item" stays inside "payload"; the real item block comes from database columns only).
// build-queue-dispatch (QD-A06): the item block also says where the item came from, from COLUMNS only: source "run" when a run's Add to queue step created it (AddedByRunId set), else
// "other"; addedByRunId; batchId. This is provenance, NOT trust: a run-added item's content was bound from data the author may not have written. A payload that is not valid JSON is passed as a
// JSON string. A payload over the size limit is refused for this attempt. Pure and deterministic (no I/O), so it is the same on a replay.

namespace AgentPlatform.QueueConsumer.Application;

using System.Text;
using System.Text.Json;

using AgentPlatform.QueuesService.Application.Models;

/// <summary>Builds a queue item's run input.</summary>
public static class QueueRunInput
{
    /// <summary>The fixed refusal text for an oversize payload (never the payload itself).</summary>
    public const string PayloadTooLargeMessage = "The item payload is larger than the limit for a queue item run; no run was started.";

    /// <summary>Builds the run input for one claimed item.</summary>
    /// <param name="item">The claimed item (ids and reference come from its columns).</param>
    /// <param name="attempt">The attempt number of this run (1 for the first run ever started for the item).</param>
    /// <param name="maxPayloadBytes">The largest payload accepted, in UTF-8 bytes.</param>
    /// <param name="json">The input document when the build succeeded.</param>
    /// <returns>True when built; false when the payload is over the limit (nothing is built).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse a payload whose UTF-8 size is over the limit.
    /// 2. Write the item block from the item's own columns.
    /// 3. Parse the payload; valid JSON is written back as a JSON value under "payload", anything else as a JSON string.
    /// </remarks>
    public static bool TryBuild(QueueItem item, int attempt, int maxPayloadBytes, out string json)
    {
        ArgumentNullException.ThrowIfNull(item);
        json = string.Empty;
        var content = item.SpecificContentJson ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(content) > maxPayloadBytes)
        {
            return false;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("item");
            writer.WriteString("id", item.ItemId);
            writer.WriteString("queueId", item.QueueId);
            if (item.Reference is null)
            {
                writer.WriteNull("reference");
            }
            else
            {
                writer.WriteString("reference", item.Reference);
            }

            writer.WriteNumber("attempt", attempt);
            writer.WriteString("source", item.AddedByRunId is null ? "other" : "run");
            if (item.AddedByRunId is { } addedBy)
            {
                writer.WriteString("addedByRunId", addedBy);
            }
            else
            {
                writer.WriteNull("addedByRunId");
            }

            if (item.BatchId is null)
            {
                writer.WriteNull("batchId");
            }
            else
            {
                writer.WriteString("batchId", item.BatchId);
            }

            writer.WriteEndObject();

            writer.WritePropertyName("payload");
            try
            {
                using var payload = JsonDocument.Parse(content);
                payload.RootElement.WriteTo(writer);
            }
            catch (JsonException)
            {
                writer.WriteStringValue(content);
            }

            writer.WriteEndObject();
        }

        json = Encoding.UTF8.GetString(stream.ToArray());
        return true;
    }
}
