// File: RunHistoryParser.cs
// Turns a Durable Task Framework history (the JSON array TaskHubClient.GetOrchestrationHistoryAsync
// returns) into per-node execution steps. This is the ONLY per-node data source that is real: the
// Agent Runner executes every ordinary node as one "NodeExecutionActivity" activity, so DTF's own
// history records, for each node execution, when it was scheduled (TaskScheduled, whose input is
// the NodeContext) and how it ended (TaskCompleted with the NodeResult, or TaskFailed). The
// denormalized execution.NodeExecutionLog table exists in the schema but nothing ever writes to
// it, so it is deliberately not used.
//
// Coupling note: this relies on the Runner's activity name and on the NodeContext/NodeResult JSON
// property names (NodeId, NodeType, NodeVisitCount, Status, ...). Those shapes are pinned by a test
// in the Agent Runner suite (RunHistoryContractTests) so a rename there fails loudly instead of
// silently blanking Studio's run view.
//
// Known limit, stated rather than papered over: orchestration-level nodes (wait, fork, join,
// for-each, sub-workflow, transform) and a node that fails before its activity is scheduled leave
// no activity record. The Runner reports those in its final output (ParseInlineSteps), so they only
// appear once a run has completed; while it runs, a wait shows up only as WaitingUntilUtc.
//
// Pure function over a string: no I/O, no clock - which is why it is unit-tested against a history
// captured from a real run (Fixtures/run-history-real-sample.json).

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Models;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Parses a Durable Task history into <see cref="RunNodeStep"/>s.</summary>
public static partial class RunHistoryParser
{
    // DurableTask.Core.History.EventType numeric values (stable, serialized by number in the history JSON).
    private const int EventTaskScheduled = 4;
    private const int EventTaskCompleted = 5;
    private const int EventTaskFailed = 6;
    private const int EventTimerCreated = 10;
    private const int EventTimerFired = 11;

    private const string NodeActivityNameSuffix = "NodeExecutionActivity";
    private const string ApprovalResolvedEventName = "ApprovalResolved";

    // NodeExecutionStatus / NodeErrorCategory numeric values, as the Runner serializes them.
    private static readonly string[] ErrorCategories = { "Transient", "ToolFailure", "CredentialFailure", "Validation", "Unknown" };

    /// <summary>Parses a history JSON array; returns an empty result for null/blank/invalid input.</summary>
    /// <param name="historyJson">The raw history JSON array.</param>
    public static ParsedRunHistory Parse(string? historyJson)
    {
        if (string.IsNullOrWhiteSpace(historyJson))
        {
            return new ParsedRunHistory(Array.Empty<RunNodeStep>(), null);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(historyJson);
        }
        catch (JsonException)
        {
            return new ParsedRunHistory(Array.Empty<RunNodeStep>(), null);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new ParsedRunHistory(Array.Empty<RunNodeStep>(), null);
            }

            var steps = new List<RunNodeStep>();
            var stepByTaskId = new Dictionary<int, int>();
            var openTimers = new Dictionary<int, DateTime>();

            // Retry-backoff detection (section 22, C1): the Runner's retry timer is created straight
            // after a failed attempt of a node whose policy allows another attempt, with no activity
            // scheduled in between. The timer carries no node id in history, so the evidence is the
            // ORDER of events: failed-retryable attempt -> timer created -> (still open).
            var maxAttemptsByTask = new Dictionary<int, (string Key, int Max)>();
            var failedAttempts = new Dictionary<string, int>(StringComparer.Ordinal);
            var lastEvent = LastNodeEvent.None;

            foreach (var e in document.RootElement.EnumerateArray())
            {
                switch (GetInt(e, "EventType"))
                {
                    case EventTaskScheduled:
                        OnTaskScheduled(e, steps, stepByTaskId);
                        RememberPolicy(e, maxAttemptsByTask);
                        lastEvent = LastNodeEvent.Other;
                        break;
                    case EventTaskCompleted:
                        OnTaskCompleted(e, steps, stepByTaskId);
                        lastEvent = IsRetryableFailure(e, steps, stepByTaskId, maxAttemptsByTask, failedAttempts)
                            ? LastNodeEvent.RetryableFailure
                            : LastNodeEvent.Other;
                        break;
                    case EventTaskFailed:
                        OnTaskFailed(e, steps, stepByTaskId);
                        lastEvent = LastNodeEvent.Other;
                        break;
                    case EventTimerCreated:
                        if (GetInt(e, "EventId") is { } timerId && GetDate(e, "FireAt") is { } fireAt)
                        {
                            openTimers[timerId] = fireAt;
                        }

                        lastEvent = lastEvent == LastNodeEvent.RetryableFailure ? LastNodeEvent.RetryTimer : LastNodeEvent.Other;
                        break;
                    case EventTimerFired:
                        if (GetInt(e, "TimerId") is { } firedId)
                        {
                            openTimers.Remove(firedId);
                        }

                        break;
                }
            }

            // A cancelled timeout timer stays open in history until it would have fired, so an open
            // timer alone doesn't mean a wait: a node with a one-hour timeout that finished in a second
            // leaves one behind. So nothing is timer-waiting while a node runs or is paused on a person.
            // With several open, the earliest is reported: history can't tell a cancelled timer from a
            // live one, so a stale timer earlier than a longer real wait will show too soon, which is
            // the less misleading way to be wrong.
            var nodeIsBusy = steps.Any(s => s.State is RunNodeState.Running or RunNodeState.WaitingOnApproval or RunNodeState.Waiting);
            DateTime? waitingUntil = openTimers.Count == 0 || nodeIsBusy ? null : openTimers.Values.Min();
            var awaitingApproval = steps.Any(s => s.State == RunNodeState.WaitingOnApproval);
            var inRetryBackoff = lastEvent == LastNodeEvent.RetryTimer && openTimers.Count > 0;
            return new ParsedRunHistory(steps, waitingUntil, awaitingApproval, inRetryBackoff);
        }
    }

    /// <summary>Reads the steps a completed run reported in its output; empty for null/blank/invalid input or an output that has none.</summary>
    /// <param name="outputJson">The run's WorkflowRunOutput JSON.</param>
    public static IReadOnlyList<RunNodeStep> ParseInlineSteps(string? outputJson)
    {
        if (!TryParseObject(outputJson, out var output))
        {
            return Array.Empty<RunNodeStep>();
        }

        using (output)
        {
            if (!output.RootElement.TryGetProperty("InlineSteps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<RunNodeStep>();
            }

            var parsed = new List<RunNodeStep>();
            foreach (var step in steps.EnumerateArray())
            {
                if (GetString(step, "NodeId") is { } nodeId && GetDate(step, "StartedAt") is { } startedAt)
                {
                    var succeeded = step.TryGetProperty("Succeeded", out var s) && s.ValueKind == JsonValueKind.True;
                    parsed.Add(new RunNodeStep(
                        nodeId,
                        GetString(step, "NodeType") ?? "unknown",
                        GetInt(step, "Visit") ?? 1,
                        succeeded ? RunNodeState.Succeeded : RunNodeState.Failed,
                        startedAt,
                        GetDate(step, "CompletedAt"),
                        GetString(step, "Summary"),
                        GetString(step, "ErrorCategory"),
                        GetString(step, "ErrorMessage")));
                }
            }

            return parsed;
        }
    }

    /// <summary>
    /// Finds what the node before an approval produced: the PreviousOutputPayloadJson the Runner
    /// handed to the approval node's first activity (the one that asks for the decision).
    /// </summary>
    /// <param name="historyJson">The raw history JSON array.</param>
    /// <param name="nodeId">The approval node's id.</param>
    /// <returns>The preceding output JSON, or null when the history has none for that node.</returns>
    public static string? FindPreviousOutput(string? historyJson, string nodeId)
    {
        if (string.IsNullOrWhiteSpace(historyJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(historyJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var e in document.RootElement.EnumerateArray())
            {
                if (GetInt(e, "EventType") != EventTaskScheduled)
                {
                    continue;
                }

                var name = GetString(e, "Name");
                if (name is null || !name.EndsWith(NodeActivityNameSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var node = TryFirstArrayObject(GetString(e, "Input"));
                if (node is { } n && GetString(n, "NodeId") == nodeId && GetString(n, "ExternalEventPayloadJson") is null)
                {
                    return GetString(n, "PreviousOutputPayloadJson");
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private enum LastNodeEvent
    {
        None,
        Other,
        RetryableFailure,
        RetryTimer,
    }

    /// <summary>Remembers the MaxAttempts of a scheduled node activity, keyed by node id and visit.</summary>
    private static void RememberPolicy(JsonElement e, Dictionary<int, (string Key, int Max)> maxAttemptsByTask)
    {
        var name = GetString(e, "Name");
        if (name is null || !name.EndsWith(NodeActivityNameSuffix, StringComparison.Ordinal) || GetInt(e, "EventId") is not { } taskId)
        {
            return;
        }

        var node = TryFirstArrayObject(GetString(e, "Input"));
        if (node is not { } n || GetString(n, "NodeId") is not { } nodeId)
        {
            return;
        }

        var max = 1;
        if (n.TryGetProperty("Properties", out var props) && props.ValueKind == JsonValueKind.Object
            && GetString(props, "MaxAttempts") is { } raw && int.TryParse(raw, out var parsed))
        {
            max = parsed;
        }

        maxAttemptsByTask[taskId] = ($"{nodeId}#{GetInt(n, "NodeVisitCount") ?? 1}", max);
    }

    /// <summary>True when a completed activity is a non-validation failure of a node with attempts left.</summary>
    private static bool IsRetryableFailure(
        JsonElement e,
        List<RunNodeStep> steps,
        Dictionary<int, int> stepByTaskId,
        Dictionary<int, (string Key, int Max)> maxAttemptsByTask,
        Dictionary<string, int> failedAttempts)
    {
        if (GetInt(e, "TaskScheduledId") is not { } taskId
            || !stepByTaskId.TryGetValue(taskId, out var index)
            || !maxAttemptsByTask.TryGetValue(taskId, out var policy))
        {
            return false;
        }

        var step = steps[index];
        if (step.State != RunNodeState.Failed || step.ErrorCategory == "Validation")
        {
            return false;
        }

        failedAttempts[policy.Key] = failedAttempts.TryGetValue(policy.Key, out var n) ? n + 1 : 1;
        return failedAttempts[policy.Key] < policy.Max;
    }

    /// <summary>Opens a step when a node activity is scheduled, ignoring other activities such as the graph load, which are not nodes.</summary>
    private static void OnTaskScheduled(JsonElement e, List<RunNodeStep> steps, Dictionary<int, int> stepByTaskId)
    {
        var name = GetString(e, "Name");
        if (name is null || !name.EndsWith(NodeActivityNameSuffix, StringComparison.Ordinal) || GetInt(e, "EventId") is not { } taskId)
        {
            return;
        }

        // The activity input is a JSON array holding one serialized NodeContext (as a JSON string).
        var node = TryFirstArrayObject(GetString(e, "Input"));
        var nodeId = node is { } n ? GetString(n, "NodeId") : null;
        if (nodeId is null)
        {
            return;
        }

        var nodeType = GetString(node!.Value, "NodeType") ?? "unknown";
        var visit = GetInt(node.Value, "NodeVisitCount") ?? 1;
        var resumed = GetString(node.Value, "ExternalEventPayloadJson") is not null;
        var startedAt = GetDate(e, "Timestamp") ?? default;

        // An approval node runs twice: once to ask for the event, again after it resolves. That is
        // ONE step to a reader, so the resume re-opens the waiting step instead of adding a row.
        if (resumed)
        {
            var waitingIndex = steps.FindLastIndex(s => s.NodeId == nodeId && s.State is RunNodeState.WaitingOnApproval or RunNodeState.Waiting);
            if (waitingIndex >= 0)
            {
                steps[waitingIndex] = steps[waitingIndex] with { State = RunNodeState.Running, CompletedAt = null };
                stepByTaskId[taskId] = waitingIndex;
                return;
            }
        }

        steps.Add(new RunNodeStep(nodeId, nodeType, visit, RunNodeState.Running, startedAt, null, null, null, null));
        stepByTaskId[taskId] = steps.Count - 1;
    }

    /// <summary>Closes a step from the activity's result. A completed activity can still be a failed or waiting node, because executors report those as results rather than exceptions.</summary>
    private static void OnTaskCompleted(JsonElement e, List<RunNodeStep> steps, Dictionary<int, int> stepByTaskId)
    {
        if (GetInt(e, "TaskScheduledId") is not { } taskId || !stepByTaskId.TryGetValue(taskId, out var index))
        {
            return;
        }

        var completedAt = GetDate(e, "Timestamp");
        var step = steps[index];
        if (!TryParseObject(GetString(e, "Result"), out var result))
        {
            steps[index] = step with { State = RunNodeState.Succeeded, CompletedAt = completedAt };
            return;
        }

        using (result)
        {
            var root = result.RootElement;
            var summary = GetString(root, "OutputSummary");
            switch (GetInt(root, "Status"))
            {
                case 1 when step.NodeType == "decision" && CategoryName(GetInt(root, "ErrorCategory")) is null:
                    // A decision's "No" is a routing answer (Status Failed, no error category), not a failed step (G7).
                    // A decision that errors carries a category, so it falls through to the Failed case below.
                    steps[index] = step with { State = RunNodeState.Succeeded, CompletedAt = completedAt, Summary = summary };
                    break;
                case 1:
                    steps[index] = step with
                    {
                        State = RunNodeState.Failed,
                        CompletedAt = completedAt,
                        Summary = summary,
                        ErrorCategory = CategoryName(GetInt(root, "ErrorCategory")),
                        ErrorMessage = GetString(root, "ErrorMessage"),
                    };
                    break;
                case 2:
                    var approval = string.Equals(GetString(root, "ExternalEventName"), ApprovalResolvedEventName, StringComparison.Ordinal);
                    steps[index] = step with
                    {
                        State = approval ? RunNodeState.WaitingOnApproval : RunNodeState.Waiting,
                        CompletedAt = null,
                        Summary = summary,
                    };
                    break;
                default:
                    steps[index] = step with { State = RunNodeState.Succeeded, CompletedAt = completedAt, Summary = summary };
                    break;
            }
        }
    }

    /// <summary>Marks a step failed when its activity threw. Executors are meant to return a failed result, so this is a crash, and the reason is all there is to show.</summary>
    private static void OnTaskFailed(JsonElement e, List<RunNodeStep> steps, Dictionary<int, int> stepByTaskId)
    {
        // The activity threw (an executor is supposed to return a failed NodeResult instead, so this is a crash).
        if (GetInt(e, "TaskScheduledId") is { } taskId && stepByTaskId.TryGetValue(taskId, out var index))
        {
            steps[index] = steps[index] with
            {
                State = RunNodeState.Failed,
                CompletedAt = GetDate(e, "Timestamp"),
                ErrorCategory = "Unknown",
                ErrorMessage = GetString(e, "Reason") ?? "The node's execution threw an unhandled exception.",
            };
        }
    }

    /// <summary>Names an error category. The Runner serializes the enum by number, so an unknown number becomes null rather than a guess.</summary>
    private static string? CategoryName(int? value) =>
        value is { } v && v >= 0 && v < ErrorCategories.Length ? ErrorCategories[v] : null;

    /// <summary>Reads the first object of an activity's input, which the engine stores as a JSON array of arguments. Returns null for anything else, because a history entry must never break the whole timeline.</summary>
    private static JsonElement? TryFirstArrayObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            // Clone so the element outlives the temporary JsonDocument.
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                && doc.RootElement[0].ValueKind == JsonValueKind.Object)
            {
                return doc.RootElement[0].Clone();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>Parses a JSON object, returning false rather than throwing, for the same reason as TryFirstArrayObject.</summary>
    private static bool TryParseObject(string? json, out JsonDocument document)
    {
        document = null!;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind == JsonValueKind.Object)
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

    /// <summary>Reads a string property, or null if it is missing or another type.</summary>
    private static string? GetString(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    /// <summary>Reads an integer property, or null if it is missing or not a number.</summary>
    private static int? GetInt(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p))
        {
            return null;
        }

        // The history serializes EventId/EventType as numbers, but tolerate a numeric string.
        return p.ValueKind switch
        {
            JsonValueKind.Number when p.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(p.GetString(), out var s) => s,
            _ => null,
        };
    }

    /// <summary>Reads a timestamp as UTC, or null if it is missing or unparseable.</summary>
    private static DateTime? GetDate(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
        && DateTime.TryParse(p.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? d
            : null;
}
