// File: QueueItemProjection.cs
// Reads the three JSON columns of a work queue item (InputMetadata, AttemptsData, OutputData; migration 0076) into the plain pieces the item list, the item detail and the CSV export show
// (build-queue-dispatch). Pure: no I/O. It tolerates any stored text (an item from before 0076 has no InputMetadata or AttemptsData, and an old OutputData may still be the legacy shape): a
// column that cannot be read gives empty pieces, never an exception. Nothing is invented: category, reason code and error message come from the LAST attempt entry that ended (written by the
// queue consumer), the source and run from InputMetadata, and the output from OutputData as stored.

using System.Text.Json;

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>Who added an item.</summary>
/// <param name="RunId">The run whose step added it, or null.</param>
/// <param name="Source">workflow, console or email; null for an item from before migration 0076.</param>
public sealed record QueueAddedBy(Guid? RunId, string? Source);

/// <summary>The readable pieces of one item's JSON columns.</summary>
/// <param name="AddedBy">Source and run from InputMetadata (or the legacy AddedByRunId).</param>
/// <param name="InputMetadata">InputMetadata as stored, or null.</param>
/// <param name="AttemptsSummary">AttemptsData.summary as stored, or null.</param>
/// <param name="Attempts">AttemptsData as stored (the full document), or null.</param>
/// <param name="Category">The last ended attempt's category (Business or System), or null.</param>
/// <param name="ReasonCode">The last ended attempt's reason code, or null.</param>
/// <param name="ErrorMessage">The last ended attempt's plain message, or null.</param>
/// <param name="Output">OutputData as stored, or null.</param>
/// <param name="Result">OutputData.result when it is an object, or null.</param>
/// <param name="Fields">OutputData.fields when it is an object, or null.</param>
public sealed record QueueItemPieces(
    QueueAddedBy AddedBy,
    JsonElement? InputMetadata,
    JsonElement? AttemptsSummary,
    JsonElement? Attempts,
    string? Category,
    string? ReasonCode,
    string? ErrorMessage,
    JsonElement? Output,
    JsonElement? Result,
    JsonElement? Fields);

/// <summary>Parses an item's JSON columns.</summary>
public static class QueueItemProjection
{
    /// <summary>Reads the pieces.</summary>
    /// <param name="inputMetadata">The InputMetadata text, or null.</param>
    /// <param name="attemptsData">The AttemptsData text, or null.</param>
    /// <param name="outputData">The OutputData text, or null.</param>
    /// <param name="legacyAddedByRunId">The AddedByRunId column (used when InputMetadata is absent).</param>
    /// <returns>The pieces; empty members for anything unreadable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. InputMetadata: source and runId; the legacy column fills the run when the metadata has none (an item added by a run before 0076 has no metadata).
    /// 2. AttemptsData: the summary object, and category, reason code and message of the last entry that has an endedAt.
    /// 3. OutputData: the whole object, plus its result and fields objects.
    /// </remarks>
    public static QueueItemPieces Read(string? inputMetadata, string? attemptsData, string? outputData, Guid? legacyAddedByRunId)
    {
        var meta = Parse(inputMetadata);
        string? source = null;
        Guid? runId = legacyAddedByRunId;
        if (meta is { ValueKind: JsonValueKind.Object } m)
        {
            source = m.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            if (m.TryGetProperty("runId", out var r) && r.ValueKind == JsonValueKind.String && Guid.TryParse(r.GetString(), out var parsed))
            {
                runId = parsed;
            }
        }

        var attempts = Parse(attemptsData);
        JsonElement? summary = null;
        string? category = null, reason = null, message = null;
        if (attempts is { ValueKind: JsonValueKind.Object } a)
        {
            if (a.TryGetProperty("summary", out var sum) && sum.ValueKind == JsonValueKind.Object)
            {
                summary = sum.Clone();
            }

            if (a.TryGetProperty("attempts", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                JsonElement? last = null;
                foreach (var entry in list.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("endedAt", out _))
                    {
                        last = entry;
                    }
                }

                if (last is { } l)
                {
                    category = Text(l, "category");
                    reason = Text(l, "reasonCode");
                    message = Text(l, "errorMessage");
                }
            }
        }

        var output = Parse(outputData);
        JsonElement? result = null, fields = null;
        if (output is { ValueKind: JsonValueKind.Object } o)
        {
            if (o.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object)
            {
                result = res.Clone();
            }

            if (o.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object)
            {
                fields = f.Clone();
            }
        }

        return new QueueItemPieces(new QueueAddedBy(runId, source), meta, summary, attempts, category, reason, message, output, result, fields);
    }

    /// <summary>Reads a member of the input metadata's "fields" object as a map of name to value (empty when absent).</summary>
    /// <param name="inputMetadata">The InputMetadata text, or null.</param>
    /// <returns>The fields, in stored order.</returns>
    public static IReadOnlyList<KeyValuePair<string, JsonElement>> InputFields(string? inputMetadata)
    {
        if (Parse(inputMetadata) is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Object)
        {
            return fields.EnumerateObject().Select(p => new KeyValuePair<string, JsonElement>(p.Name, p.Value.Clone())).ToList();
        }

        return Array.Empty<KeyValuePair<string, JsonElement>>();
    }

    /// <summary>Parses text as one JSON value; null for null, blank or unreadable text.</summary>
    private static JsonElement? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a string member, or null.</summary>
    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
