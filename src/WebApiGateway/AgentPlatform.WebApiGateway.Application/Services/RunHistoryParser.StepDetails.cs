// File: RunHistoryParser.StepDetails.cs
// The step-details half of RunHistoryParser (the class is partial so the timeline half stays as it
// was). Where Parse turns the whole history into one row per node execution and keeps only summaries,
// ExtractStep pulls ONE step visit out: its input, its output payload and every attempt. It reuses the
// timeline's own event handlers (OnTaskScheduled, OnTaskCompleted, OnTaskFailed), run over only the
// events that belong to the requested node and visit, so a step's state, resume handling and error
// categories can never disagree with what the timeline shows for the same step.
//
// What counts as the step's input: the NodeContext is the only record of what a node received. Its
// Properties are the node's settings with bindings already resolved (so they hold the real URL, body
// and so on the node used) and PreviousOutputPayloadJson is what the preceding node handed over. The
// two are returned together as {"properties":{...},"previousOutput":...}. Type markers the engine's
// serializer adds ("$type") are dropped. Nothing is redacted here: the service redacts, then cuts.
//
// Pure function over a string, like the rest of the parser.

using System.Text;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Models;

namespace AgentPlatform.WebApiGateway.Application.Services;

public static partial class RunHistoryParser
{
    /// <summary>The marker property the engine's serializer adds to typed objects; it is serializer noise, not data.</summary>
    private const string TypeMarkerProperty = "$type";

    /// <summary>
    /// Extracts one step visit's input, output and attempts from a history.
    /// </summary>
    /// <param name="historyJson">The raw history JSON array.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <param name="visit">Which visit of the node (1 = first).</param>
    /// <returns>The step's history, or null when the history has no activity for that node and visit (or is blank or invalid).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the history; blank or invalid input gives null, as in Parse.
    /// 2. Walk the events in order. A scheduled node activity whose context names this node and visit is
    ///    handed to the timeline's OnTaskScheduled over a private step list: each retry attempt becomes
    ///    its own entry, and an approval's resume re-opens the waiting entry instead of adding one.
    ///    The first new entry also supplies the step's node type and input.
    /// 3. A completed or failed event whose task belongs to this step goes through the timeline's own
    ///    OnTaskCompleted / OnTaskFailed, so each attempt gets its state, end time and error. A finished
    ///    (not waiting) result also sets the step's output to that result's OutputPayloadJson, so the
    ///    last finished attempt wins; a thrown activity clears it.
    /// 4. Attempt numbers come from the context (Attempt, MaxAttempts); a context recorded before those
    ///    existed has none, so it is numbered by order with an unknown maximum.
    /// </remarks>
    public static ParsedStepHistory? ExtractStep(string? historyJson, string nodeId, int visit)
    {
        if (string.IsNullOrWhiteSpace(historyJson))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(historyJson);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var steps = new List<RunNodeStep>();
            var stepByTaskId = new Dictionary<int, int>();
            var attemptMeta = new List<(int? Attempt, int? Max)>();
            string? nodeType = null;
            string? inputJson = null;
            string? outputJson = null;

            foreach (var e in document.RootElement.EnumerateArray())
            {
                switch (GetInt(e, "EventType"))
                {
                    case EventTaskScheduled:
                        var name = GetString(e, "Name");
                        if (name is null || !name.EndsWith(NodeActivityNameSuffix, StringComparison.Ordinal))
                        {
                            break;
                        }

                        var context = TryFirstArrayObject(GetString(e, "Input"));
                        if (context is not { } c || GetString(c, "NodeId") != nodeId || (GetInt(c, "NodeVisitCount") ?? 1) != visit)
                        {
                            break;
                        }

                        var before = steps.Count;
                        OnTaskScheduled(e, steps, stepByTaskId);
                        if (steps.Count > before)
                        {
                            var attempt = GetInt(c, "Attempt");
                            var max = GetInt(c, "MaxAttempts");
                            attemptMeta.Add((attempt is > 0 ? attempt : null, max is > 0 ? max : null));
                            if (before == 0)
                            {
                                nodeType = GetString(c, "NodeType") ?? "unknown";
                                inputJson = BuildInput(c);
                            }
                        }

                        break;
                    case EventTaskCompleted:
                        if (GetInt(e, "TaskScheduledId") is { } completedTask && stepByTaskId.ContainsKey(completedTask))
                        {
                            OnTaskCompleted(e, steps, stepByTaskId);
                            if (TryParseObject(GetString(e, "Result"), out var result))
                            {
                                using (result)
                                {
                                    if (GetInt(result.RootElement, "Status") != 2)
                                    {
                                        outputJson = GetString(result.RootElement, "OutputPayloadJson");
                                    }
                                }
                            }
                        }

                        break;
                    case EventTaskFailed:
                        if (GetInt(e, "TaskScheduledId") is { } failedTask && stepByTaskId.ContainsKey(failedTask))
                        {
                            OnTaskFailed(e, steps, stepByTaskId);
                            outputJson = null;
                        }

                        break;
                }
            }

            if (steps.Count == 0)
            {
                return null;
            }

            var attempts = steps
                .Select((s, i) => new ParsedStepAttempt(
                    attemptMeta[i].Attempt ?? i + 1,
                    attemptMeta[i].Max,
                    s.StartedAt,
                    s.CompletedAt,
                    s.State,
                    s.ErrorCategory,
                    s.ErrorMessage))
                .ToList();
            return new ParsedStepHistory(nodeType ?? "unknown", inputJson, outputJson, attempts);
        }
    }

    /// <summary>
    /// Builds the step's input text from its recorded NodeContext.
    /// </summary>
    /// <param name="context">The NodeContext object.</param>
    /// <returns><c>{"properties":{...},"previousOutput":...}</c>, or null when the node received no properties and no previous output.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Copy the Properties object (dropping the serializer's type marker); none means empty.
    /// 2. Read PreviousOutputPayloadJson; when it is itself valid JSON embed it as JSON, otherwise as a string.
    /// 3. When both are empty return null: there was no input to show.
    /// </remarks>
    private static string? BuildInput(JsonElement context)
    {
        var hasProperties = false;
        if (context.TryGetProperty("Properties", out var props) && props.ValueKind == JsonValueKind.Object)
        {
            hasProperties = props.EnumerateObject().Any(p => p.Name != TypeMarkerProperty);
        }

        var previous = GetString(context, "PreviousOutputPayloadJson");
        if (!hasProperties && string.IsNullOrEmpty(previous))
        {
            return null;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("properties");
            if (hasProperties)
            {
                foreach (var p in props.EnumerateObject().Where(p => p.Name != TypeMarkerProperty))
                {
                    writer.WritePropertyName(p.Name);
                    p.Value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
            if (!string.IsNullOrEmpty(previous))
            {
                writer.WritePropertyName("previousOutput");
                if (TryParseObjectOrArray(previous, out var parsed))
                {
                    using (parsed)
                    {
                        parsed.RootElement.WriteTo(writer);
                    }
                }
                else
                {
                    writer.WriteStringValue(previous);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Parses text as JSON when it is an object or array (a bare number or word is kept as the string it was).</summary>
    /// <param name="json">The text.</param>
    /// <param name="document">The parsed document, when true is returned.</param>
    private static bool TryParseObjectOrArray(string json, out JsonDocument document)
    {
        document = null!;
        try
        {
            var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                document = parsed;
                return true;
            }

            parsed.Dispose();
        }
        catch (JsonException)
        {
        }

        return false;
    }
}
