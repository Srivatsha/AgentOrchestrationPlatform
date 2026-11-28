// File: QueueInputMetadata.cs
// Builds the InputMetadata JSON of a work queue item (build-queue-dispatch, owner decision of 2026-11-28, item 4). It is written ONCE when the item is added (no UPDATE writes it and EF ignores
// it after save; there is no database trigger) and says where the item came from, in a fixed shape the same for every queue and every source:
//   { "v":1, "source":"workflow|console|email", "runId":"..", "workflowVersionId":"..", "step":"<node id>", "batch":"..", "row":n, "addedAt":"<UTC ISO>", "fields":{ name: value, .. } }
// Members that do not apply are left out (a console item has no runId, step, batch or row). addedAt comes from the SERVER clock, never from the caller; runId, workflowVersionId and step come
// from the validated run and the pinned graph, never from request data. Only `fields` holds author data, validated by QueueFieldRules and cleaned of secrets before it gets here.
// The result is capped at 8 KB (characters), the same as the column's CHECK, so a refusal here is a clean 422 and never a database error.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.QueuesService.Application.Dispatch;

/// <summary>Builds the InputMetadata JSON.</summary>
public static class QueueInputMetadata
{
    /// <summary>The metadata source of an item a run's Add to work queue step added.</summary>
    public const string SourceWorkflow = "workflow";

    /// <summary>The metadata source of an item added in the Console.</summary>
    public const string SourceConsole = "console";

    /// <summary>The metadata source of an item an email intake delivered.</summary>
    public const string SourceEmail = "email";

    /// <summary>The largest InputMetadata, in characters (the column's CHECK).</summary>
    public const int MaxLength = 8192;

    /// <summary>Builds the JSON text.</summary>
    /// <param name="source">workflow, console or email.</param>
    /// <param name="runId">The adding run, or null.</param>
    /// <param name="workflowVersionId">The run's pinned workflow version, or null.</param>
    /// <param name="step">The adding step's node id, or null.</param>
    /// <param name="batch">The batch id, or null.</param>
    /// <param name="row">The row number of a bulk add, or null.</param>
    /// <param name="addedAtUtc">The server clock.</param>
    /// <param name="fields">The validated fields (name to value), or null.</param>
    /// <returns>The compact JSON, or null when it would be longer than <see cref="MaxLength"/> characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Write v and source, then each member that applies, then addedAt as a UTC ISO text.
    /// 2. Write the fields object when there is at least one field.
    /// 3. Return null for an over-long result so the caller can refuse it with a fixed code.
    /// </remarks>
    public static string? Build(string source, Guid? runId, Guid? workflowVersionId, string? step, string? batch, int? row, DateTime addedAtUtc, IReadOnlyList<KeyValuePair<string, JsonElement>>? fields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteString("source", source);
            if (runId is { } run)
            {
                writer.WriteString("runId", run);
            }

            if (workflowVersionId is { } version && version != Guid.Empty)
            {
                writer.WriteString("workflowVersionId", version);
            }

            if (step is not null)
            {
                writer.WriteString("step", step);
            }

            if (batch is not null)
            {
                writer.WriteString("batch", batch);
            }

            if (row is { } rowNumber)
            {
                writer.WriteNumber("row", rowNumber);
            }

            writer.WriteString("addedAt", DateTime.SpecifyKind(addedAtUtc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            if (fields is { Count: > 0 })
            {
                writer.WriteStartObject("fields");
                foreach (var pair in fields)
                {
                    writer.WritePropertyName(pair.Key);
                    pair.Value.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        var text = Encoding.UTF8.GetString(stream.ToArray());
        return text.Length > MaxLength ? null : text;
    }
}
