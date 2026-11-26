// File: ToolResultWindow.cs
// Tool-result windowing for agent runs (build-agent-execution-performance). Every iteration of an agent loop resends the
// whole conversation, so a long page text or table returned several turns ago keeps being paid for. This pure function
// replaces the result text of OLDER tool outcomes (all but the newest N) with one deterministic, value-free line, in place:
// same tool call id, same pairing with its tool_use, same provider message shape. It never changes the context it is given
// (the Run page keeps full results through HarnessToolCallRecord) and has no clock, randomness or I/O, so the same turns and
// settings always produce byte-identical output and an outcome once summarised keeps the same text on every later iteration
// (a stable prefix, so the provider's prompt cache still hits up to that point).

using System.Text.Json;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Application.Services;

/// <summary>Replaces older tool results in a prompt context with a one-line summary, leaving everything else untouched.</summary>
public static class ToolResultWindow
{
    /// <summary>Platform default for how many of the newest tool results stay in full.</summary>
    public const int DefaultWindow = 3;

    /// <summary>Results this long or shorter (in characters) are never summarised: the line would barely save anything.</summary>
    public const int DefaultFloorCharacters = 600;

    /// <summary>The error codes of results the platform itself generated to steer the model; these are never altered.</summary>
    private static readonly string[] ProtectedErrorCodes =
    {
        "tool_not_allowed", "tool_call_malformed", "tool_limit_exceeded", "invalid_result", "duplicate_id"
    };

    /// <summary>
    /// Returns the context to render for the next model call: the same context when nothing needs summarising, otherwise a copy
    /// whose older, long tool results are replaced by a summary line.
    /// </summary>
    /// <param name="context">The run's real context; never modified.</param>
    /// <param name="window">How many of the newest tool outcomes keep their full text; 0 or less turns windowing off.</param>
    /// <param name="floorCharacters">Results of at most this many characters are kept in full.</param>
    /// <returns>The context to assemble the prompt from.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A window of 0 or less returns the context unchanged (windowing off).
    /// 2. Map every tool call id to its tool name from the Assistant turns.
    /// 3. Walk the ToolResult turns newest first, counting outcomes; the first <paramref name="window"/> outcomes are kept.
    /// 4. Every older outcome whose text is longer than the floor, and is not a platform-generated refusal or rejection, is replaced
    ///    by <see cref="Summarize"/>; the turn is copied with its id and time kept (no clock, no new identity).
    /// 5. Assistant turns, User turns (the pinned task and repair turns), System turns and the compaction summary are passed through as is.
    /// </remarks>
    public static AgentContext Apply(AgentContext context, int window, int floorCharacters = DefaultFloorCharacters)
    {
        if (window <= 0 || context.Turns.Count == 0)
        {
            return context;
        }

        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var turn in context.Turns)
        {
            foreach (var call in turn.ToolCalls)
            {
                toolNames[call.ToolCallId] = call.ToolName;
            }
        }

        var turns = context.Turns.ToArray();
        var seen = 0;
        var changed = false;
        for (var i = turns.Length - 1; i >= 0; i--)
        {
            var turn = turns[i];
            if (turn.Role != AgentTurnRole.ToolResult || turn.ToolCallOutcomes.Count == 0)
            {
                continue;
            }

            var outcomes = turn.ToolCallOutcomes;
            var replaced = new ToolCallOutcome[outcomes.Count];
            var turnChanged = false;
            // Newest first within the turn as well: the last outcome of the newest turn is the newest result.
            for (var j = outcomes.Count - 1; j >= 0; j--)
            {
                var outcome = outcomes[j];
                seen++;
                if (seen > window && outcome.ResultJson.Length > floorCharacters && !IsPlatformGenerated(outcome))
                {
                    var name = toolNames.TryGetValue(outcome.ToolCallId, out var known) ? known : "unknown";
                    replaced[j] = outcome with { ResultJson = Summarize(name, outcome) };
                    turnChanged = true;
                }
                else
                {
                    replaced[j] = outcome;
                }
            }

            if (turnChanged)
            {
                turns[i] = turn.WithToolCallOutcomes(replaced);
                changed = true;
            }
        }

        return changed ? context.WithReplacedTurns(turns) : context;
    }

    /// <summary>Builds the one-line replacement for an old tool result. Contains no value from the result, only its size and row count.</summary>
    /// <param name="toolName">The tool's name (as the model called it).</param>
    /// <param name="outcome">The outcome being replaced.</param>
    /// <returns>The summary line.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Outcome is succeeded or failed from the recorded flag.
    /// 2. Size is the result's length in characters.
    /// 3. When the result is a JSON object with an integer rowCount, or a rows array, add rows=N (a count, never a value).
    /// </remarks>
    public static string Summarize(string toolName, ToolCallOutcome outcome)
    {
        var rows = TryRowCount(outcome.ResultJson);
        var rowPart = rows is null ? string.Empty : $" rows={rows.Value}";
        return $"[result omitted to save context] tool={toolName} outcome={(outcome.Succeeded ? "succeeded" : "failed")} size={outcome.ResultJson.Length} chars{rowPart}. Call the tool again if you need it.";
    }

    /// <summary>True for a result the platform wrote itself to steer the model (a refusal or a rejected submission): these stay in full.</summary>
    /// <param name="outcome">The outcome to test.</param>
    /// <returns>Whether the result is a platform refusal or rejection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only a failed outcome can be one.
    /// 2. Parse it as JSON; a top-level string "error" equal to one of the known platform codes marks it.
    /// </remarks>
    private static bool IsPlatformGenerated(ToolCallOutcome outcome)
    {
        if (outcome.Succeeded)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(outcome.ResultJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                && Array.IndexOf(ProtectedErrorCodes, error.GetString()) >= 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads a row count from a JSON result: a top-level integer rowCount, else the length of a top-level rows array.</summary>
    /// <param name="resultJson">The result text.</param>
    /// <returns>The count, or null when the text is not such a JSON object.</returns>
    private static int? TryRowCount(string resultJson)
    {
        try
        {
            using var document = JsonDocument.Parse(resultJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("rowCount", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n) && n >= 0)
            {
                return n;
            }

            if (root.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
            {
                return rows.GetArrayLength();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
