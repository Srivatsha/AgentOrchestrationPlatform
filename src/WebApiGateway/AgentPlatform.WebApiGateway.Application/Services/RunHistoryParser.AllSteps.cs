// File: RunHistoryParser.AllSteps.cs
// The all-steps half of RunHistoryParser (build-run-readability). ExtractStep pulls ONE step visit out of a
// history; the paged steps route needs every visit with its payloads, and calling ExtractStep once per visit
// would parse and walk the same history N times. ExtractAllSteps walks the history ONCE and keeps one builder
// per (node id, visit), using the same timeline event handlers (OnTaskScheduled, OnTaskCompleted, OnTaskFailed)
// that ExtractStep and Parse use, so a step's state, resume handling and error categories can never disagree
// with the timeline or the step drawer. Nothing is redacted here: the service masks and redacts, then cuts.
//
// Pure function over a string, like the rest of the parser.

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Models;

namespace AgentPlatform.WebApiGateway.Application.Services;

public static partial class RunHistoryParser
{
    /// <summary>Collects one step visit's events while the history is walked once.</summary>
    private sealed class StepBuilder
    {
        /// <summary>The node id.</summary>
        public required string NodeId { get; init; }

        /// <summary>The visit number.</summary>
        public required int Visit { get; init; }

        /// <summary>One entry per attempt (the timeline handlers fill these in).</summary>
        public List<RunNodeStep> Steps { get; } = new();

        /// <summary>Task id to index into <see cref="Steps"/>, private to this visit.</summary>
        public Dictionary<int, int> StepByTaskId { get; } = new();

        /// <summary>Attempt number and maximum recorded in each attempt's context.</summary>
        public List<(int? Attempt, int? Max)> AttemptMeta { get; } = new();

        /// <summary>Node type from the first attempt's context.</summary>
        public string? NodeType { get; set; }

        /// <summary>Input built from the first attempt's context.</summary>
        public string? InputJson { get; set; }

        /// <summary>Output of the last finished attempt.</summary>
        public string? OutputJson { get; set; }
    }

    /// <summary>
    /// Extracts every step visit's input, output and attempts from a history in one pass.
    /// </summary>
    /// <param name="historyJson">The raw history JSON array.</param>
    /// <returns>One entry per node visit that has activity, in the order the visits first started; empty for a blank or invalid history.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the history once; blank, invalid or non-array input gives an empty list.
    /// 2. For a scheduled node activity, find or create the builder for its (node id, visit) and hand the event to the
    ///    timeline's OnTaskScheduled over that builder's private list. The first new entry also sets node type and input,
    ///    and the task id is remembered globally so the later completion finds its builder.
    /// 3. A completed or failed event is routed to the builder that owns its task id and handled exactly as ExtractStep does
    ///    (a finished result sets the output, a thrown activity clears it).
    /// 4. Turn each builder into a <see cref="ParsedStepHistory"/> with attempt numbers from the context (or by order).
    /// </remarks>
    public static IReadOnlyList<ParsedStepVisit> ExtractAllSteps(string? historyJson)
    {
        if (string.IsNullOrWhiteSpace(historyJson))
        {
            return Array.Empty<ParsedStepVisit>();
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(historyJson);
        }
        catch (JsonException)
        {
            return Array.Empty<ParsedStepVisit>();
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<ParsedStepVisit>();
            }

            var builders = new List<StepBuilder>();
            var byKey = new Dictionary<(string NodeId, int Visit), StepBuilder>();
            var byTask = new Dictionary<int, StepBuilder>();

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
                        if (context is not { } c || GetString(c, "NodeId") is not { } nodeId || GetInt(e, "EventId") is not { } taskId)
                        {
                            break;
                        }

                        var visit = GetInt(c, "NodeVisitCount") ?? 1;
                        if (!byKey.TryGetValue((nodeId, visit), out var builder))
                        {
                            builder = new StepBuilder { NodeId = nodeId, Visit = visit };
                            byKey[(nodeId, visit)] = builder;
                            builders.Add(builder);
                        }

                        var before = builder.Steps.Count;
                        OnTaskScheduled(e, builder.Steps, builder.StepByTaskId);
                        if (builder.Steps.Count > before)
                        {
                            var attempt = GetInt(c, "Attempt");
                            var max = GetInt(c, "MaxAttempts");
                            builder.AttemptMeta.Add((attempt is > 0 ? attempt : null, max is > 0 ? max : null));
                            if (before == 0)
                            {
                                builder.NodeType = GetString(c, "NodeType") ?? "unknown";
                                builder.InputJson = BuildInput(c);
                            }
                        }

                        if (builder.StepByTaskId.ContainsKey(taskId))
                        {
                            byTask[taskId] = builder;
                        }

                        break;
                    case EventTaskCompleted:
                        if (GetInt(e, "TaskScheduledId") is { } completedTask && byTask.TryGetValue(completedTask, out var completedBuilder))
                        {
                            OnTaskCompleted(e, completedBuilder.Steps, completedBuilder.StepByTaskId);
                            if (TryParseObject(GetString(e, "Result"), out var result))
                            {
                                using (result)
                                {
                                    if (GetInt(result.RootElement, "Status") != 2)
                                    {
                                        completedBuilder.OutputJson = GetString(result.RootElement, "OutputPayloadJson");
                                    }
                                }
                            }
                        }

                        break;
                    case EventTaskFailed:
                        if (GetInt(e, "TaskScheduledId") is { } failedTask && byTask.TryGetValue(failedTask, out var failedBuilder))
                        {
                            OnTaskFailed(e, failedBuilder.Steps, failedBuilder.StepByTaskId);
                            failedBuilder.OutputJson = null;
                        }

                        break;
                }
            }

            return builders
                .Where(b => b.Steps.Count > 0)
                .Select(b =>
                {
                    var attempts = b.Steps
                        .Select((s, i) => new ParsedStepAttempt(
                            b.AttemptMeta[i].Attempt ?? i + 1, b.AttemptMeta[i].Max, s.StartedAt, s.CompletedAt, s.State, s.ErrorCategory, s.ErrorMessage))
                        .ToList();
                    return new ParsedStepVisit(b.NodeId, b.Visit, new ParsedStepHistory(b.NodeType ?? "unknown", b.InputJson, b.OutputJson, attempts), b.Steps[^1].Summary);
                })
                .ToList();
        }
    }
}
