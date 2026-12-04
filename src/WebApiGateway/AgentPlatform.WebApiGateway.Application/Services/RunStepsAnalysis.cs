// File: RunStepsAnalysis.cs
// Pure helpers behind RunStepsService (build-run-readability): turning parsed history into per-visit facts,
// reading an agent step's recorded output (the shape AgentInvokeNodeExecutor.BuildOutput writes: agentId,
// agentVersionId, agentName, versionNumber, turnText, iterationsUsed, toolCallCount, refusedToolCalls and
// toolCalls[] of {iteration, toolName, arguments, outcome, result}), mapping node type keys to a kind, and
// building the run's issue list. Nothing here does I/O or cleaning of its own: raw text only ever leaves this
// file through the Clean delegate the service passes in, and the flags it computes (hasProblems, the artifact
// marker) are booleans, so they cannot leak a value.

using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.WebApiGateway.Application.Models;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>One tool call as recorded, before cleaning.</summary>
/// <param name="Index">0-based position in the recorded order.</param>
/// <param name="Iteration">The agent iteration.</param>
/// <param name="ToolName">Raw tool name.</param>
/// <param name="Outcome">succeeded, refused or failed.</param>
/// <param name="Arguments">Raw arguments text.</param>
/// <param name="Result">Raw result text.</param>
/// <param name="CalleeName">For a call to a delegate agent, the called agent's display name as the Runner recorded it; null for every other tool.</param>
internal sealed record RawToolCall(int Index, int Iteration, string ToolName, string Outcome, string? Arguments, string? Result, string? CalleeName = null)
{
    /// <summary>True when the Runner cut this field at its 2,000 character recording cap (it appends "...").</summary>
    public static bool WasCutByRunner(string? text) => text is { Length: RunStepsAnalysis.RunnerCappedLength } && text.EndsWith("...", StringComparison.Ordinal);
}

/// <summary>An agent step's recorded output, before cleaning.</summary>
internal sealed record RawAgentOutput(
    string? AgentId, string? AgentVersionId, string? AgentName, int? VersionNumber, int IterationsUsed, int ToolCallCount, int RefusedToolCalls, string? TurnText, IReadOnlyList<RawToolCall> Calls, RawAgentTree? Tree = null);

/// <summary>One delegated call of an agent step's recorded tree, before cleaning (build-agents-as-tools).</summary>
internal sealed record RawTreeCall(
    Guid CallId, Guid? ParentCallId, string? AgentName, int VersionNumber, string Kind, int Depth, string State, string? RefusalCode, long InputTokens, long OutputTokens, decimal CostUsd, long DurationMs);

/// <summary>An agent step's recorded delegation tree, before cleaning.</summary>
internal sealed record RawAgentTree(IReadOnlyList<RawTreeCall> Calls, bool Truncated);

/// <summary>One drawn line of a Router step, as recorded in the step's output.</summary>
/// <param name="Name">The line name.</param>
/// <param name="Description">What belongs on the line.</param>
/// <param name="Taken">True for the line the run took.</param>
internal sealed record RawRouterLine(string Name, string? Description, bool Taken);

/// <summary>A Router step's recorded decision, before cleaning (build-router-step, 17.1a).</summary>
internal sealed record RawRouterOutput(string? Line, string? Reason, bool Fallback, string? Cause, string? FallbackLine, string? Status, IReadOnlyList<RawRouterLine> Lines);

/// <summary>Everything the service knows about one step visit before cleaning.</summary>
internal sealed class RunStepFacts
{
    /// <summary>The graph node id.</summary>
    public required string NodeId { get; init; }

    /// <summary>The visit.</summary>
    public required int Visit { get; init; }

    /// <summary>The node type key.</summary>
    public required string NodeType { get; init; }

    /// <summary>The kind name.</summary>
    public required string Kind { get; init; }

    /// <summary>Last attempt's state.</summary>
    public required RunNodeState State { get; init; }

    /// <summary>First attempt start.</summary>
    public required DateTime StartedAt { get; init; }

    /// <summary>Last attempt end when finished.</summary>
    public DateTime? CompletedAt { get; init; }

    /// <summary>Attempts made.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Attempts allowed, when recorded.</summary>
    public int? MaxAttempts { get; init; }

    /// <summary>Failure category of the last attempt.</summary>
    public string? ErrorCategory { get; init; }

    /// <summary>Raw failure message of the last attempt.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Raw timeline summary.</summary>
    public string? Summary { get; init; }

    /// <summary>Raw input JSON.</summary>
    public string? InputJson { get; init; }

    /// <summary>Raw output JSON.</summary>
    public string? OutputJson { get; init; }

    /// <summary>The agent's recorded output, for an agent step that has one.</summary>
    public RawAgentOutput? Agent { get; init; }

    /// <summary>The recorded decision of a Router step (agent.router), or null for every other step.</summary>
    public RawRouterOutput? Router { get; init; }

    /// <summary>True when the output reports the artifact store is not configured.</summary>
    public bool ArtifactMissing { get; init; }

    /// <summary>True when the step failed, a tool call was refused or failed, or the artifact store was missing.</summary>
    public bool HasProblems { get; init; }

    /// <summary>Cleaned one-line result, computed at most once.</summary>
    public string? ResultLineCache { get; set; }

    /// <summary>True once <see cref="ResultLineCache"/> was computed.</summary>
    public bool ResultLineDone { get; set; }
}

/// <summary>Pure helpers for the Steps tab.</summary>
internal static class RunStepsAnalysis
{
    /// <summary>Length of a recorded field the Runner cut: 2,000 characters plus "...".</summary>
    public const int RunnerCappedLength = 2003;

    /// <summary>The stable code the artifact store answers with when it is not configured.</summary>
    public const string ArtifactStoreCode = "ARTIFACT_STORE_NOT_CONFIGURED";

    /// <summary>Raw input or output longer than this is "larger than the inline limit" (the per-field cap of an item).</summary>
    public const int InlineLimit = 16_000;

    /// <summary>Raw tool call text longer than this is larger than the inline limit of a tool call.</summary>
    public const int ToolCallInlineLimit = 4_000;

    /// <summary>The most issues returned.</summary>
    private const int MaxIssues = 100;

    /// <summary>The most occurrences listed on one issue (Count stays the true total).</summary>
    private const int MaxOccurrences = 50;

    private static readonly Regex CodePattern = new(
        "\"(?:errorCode|error_code|code)\"\\s*:\\s*\"(?<c>[A-Za-z0-9_.\\-]{1,64})\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>The form tool and delegated-agent errors use, {"error":"UPPER_CASE_CODE", ...}: only an upper-case code counts (a lower-case "error" word such as invalid_result is not a code), so a delegated call's refusal code (CALLEE_LOGIN_REFUSED, AGENT_OUTPUT_MISMATCH, DELEGATION_CYCLE ...) reaches the run page unchanged.</summary>
    private static readonly Regex ErrorStringPattern = new(
        "\"error\"\\s*:\\s*\"(?<c>[A-Z][A-Z0-9_]{1,63})\"",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>The kind names the route accepts for its filter.</summary>
    public static readonly IReadOnlyList<string> Kinds = new[] { "Agent", "Tool", "Rule", "Decision", "Transform", "Approval", "End", "Other" };

    /// <summary>
    /// Maps a node type key to a kind name.
    /// </summary>
    /// <param name="nodeType">The node type key, e.g. agent.invoke.</param>
    /// <returns>Agent (agent.invoke, harness.turn), Tool (toolkit.http, tool.run, notify.webhook), Decision (decision), Transform (data.transform, transform.set),
    /// Approval (approval.human), End (terminal, start, end; only terminal exists today), Rule (a type key containing "rule"; no such node type exists today), otherwise Other.</returns>
    public static string KindOf(string nodeType) => nodeType switch
    {
        // build-router-step (17.1a): a Router is an agent step that chooses a line; it counts as an agent step (it uses the model) and carries the same agent details.
        "agent.invoke" or "harness.turn" or "agent.router" => "Agent",
        "toolkit.http" or "tool.run" or "notify.webhook" => "Tool",
        "decision" => "Decision",
        "data.transform" or "transform.set" or "transform.calculate" => "Transform",
        "approval.human" => "Approval",
        "terminal" or "start" or "end" => "End",
        _ when nodeType.Contains("rule", StringComparison.OrdinalIgnoreCase) => "Rule",
        _ => "Other",
    };

    /// <summary>
    /// Builds the facts of every step visit: those the history has activity for, plus steps only the run's output reports.
    /// </summary>
    /// <param name="visits">The history's visits (one pass).</param>
    /// <param name="inlineSteps">Steps the run's own output reports (orchestration-level nodes).</param>
    /// <returns>One fact per visit, history visits first in start order, then inline steps the history does not have.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each history visit take the last attempt's state, error and end (the end only when finished, as the step drawer does).
    /// 2. Read an agent step's recorded output; compute the problem flags from it.
    /// 3. Add each inline step whose (node, visit) the history does not have: timing and outcome only, no payloads.
    /// </remarks>
    public static IReadOnlyList<RunStepFacts> BuildFacts(IReadOnlyList<ParsedStepVisit> visits, IReadOnlyList<RunNodeStep> inlineSteps)
    {
        var facts = new List<RunStepFacts>();
        foreach (var v in visits)
        {
            var first = v.History.Attempts[0];
            var last = v.History.Attempts[^1];
            var finished = last.State is RunNodeState.Succeeded or RunNodeState.Failed;
            var kind = KindOf(v.History.NodeType);
            var agent = kind == "Agent" ? ReadAgentOutput(v.History.OutputJson) : null;
            var artifact = ProducedArtifactMarker(kind, agent, v.History.OutputJson);
            var badCalls = agent?.Calls.Any(c => c.Outcome != "succeeded") ?? false;
            facts.Add(new RunStepFacts
            {
                NodeId = v.NodeId,
                Visit = v.Visit,
                NodeType = v.History.NodeType,
                Kind = kind,
                State = last.State,
                StartedAt = first.StartedAt,
                CompletedAt = finished ? last.CompletedAt : null,
                Attempts = v.History.Attempts.Count,
                MaxAttempts = last.MaxAttempts,
                ErrorCategory = last.State == RunNodeState.Failed ? last.ErrorCategory : null,
                ErrorMessage = last.State == RunNodeState.Failed ? last.ErrorMessage : null,
                Summary = v.Summary,
                InputJson = v.History.InputJson,
                OutputJson = v.History.OutputJson,
                Agent = agent,
                Router = v.History.NodeType == "agent.router" ? ReadRouterOutput(v.History.OutputJson) : null,
                ArtifactMissing = artifact,
                HasProblems = last.State == RunNodeState.Failed || badCalls || artifact,
            });
        }

        var known = new HashSet<(string, int)>(visits.Select(v => (v.NodeId, v.Visit)));
        foreach (var s in inlineSteps.Where(s => !known.Contains((s.NodeId, s.Visit))))
        {
            facts.Add(new RunStepFacts
            {
                NodeId = s.NodeId,
                Visit = s.Visit,
                NodeType = s.NodeType,
                Kind = KindOf(s.NodeType),
                State = s.State,
                StartedAt = s.StartedAt,
                CompletedAt = s.CompletedAt,
                ErrorCategory = s.State == RunNodeState.Failed ? s.ErrorCategory : null,
                ErrorMessage = s.State == RunNodeState.Failed ? s.ErrorMessage : null,
                Summary = s.Summary,
                HasProblems = s.State == RunNodeState.Failed,
            });
        }

        return facts;
    }

    /// <summary>True when a text carries the artifact-store marker: the not-configured code or an artifactUnavailable member.</summary>
    /// <param name="text">Raw text, or null.</param>
    /// <returns>True when the marker is present.</returns>
    public static bool HasArtifactMarker(string? text) =>
        text is not null && (text.Contains(ArtifactStoreCode, StringComparison.Ordinal) || text.Contains("artifactUnavailable", StringComparison.Ordinal));

    /// <summary>
    /// Decides whether a step itself produced the artifact-missing marker (never a pass-through of an earlier step's output).
    /// </summary>
    /// <param name="kind">The step's kind.</param>
    /// <param name="agent">The agent's recorded output, for an agent step.</param>
    /// <param name="outputJson">The step's raw output.</param>
    /// <returns>True for an agent step with a marked tool call result, or a Tool step whose own output is marked; false for every other kind.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Agent: any of its own recorded tool call results carries the marker.
    /// 2. Tool: its own output carries the marker.
    /// 3. End, Decision, Transform, Approval, Rule and Other only pass data along, so never.
    /// </remarks>
    public static bool ProducedArtifactMarker(string kind, RawAgentOutput? agent, string? outputJson) => kind switch
    {
        "Agent" => agent?.Calls.Any(c => HasArtifactMarker(c.Result)) ?? false,
        "Tool" => HasArtifactMarker(outputJson),
        _ => false,
    };

    /// <summary>
    /// Reads an agent step's recorded output.
    /// </summary>
    /// <param name="outputJson">The raw output JSON.</param>
    /// <returns>The recorded agent output; null when the output is not an object carrying a toolCalls array or an agent id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the object; anything else gives null.
    /// 2. Read the agent members by their recorded names; a missing member is null or 0.
    /// 3. Read toolCalls in recorded order: index = array position; each call's arguments and result are text (an object value is kept as its JSON text).
    /// </remarks>
    public static RawAgentOutput? ReadAgentOutput(string? outputJson)
    {
        if (string.IsNullOrWhiteSpace(outputJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(outputJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var hasCalls = root.TryGetProperty("toolCalls", out var callsElement) && callsElement.ValueKind == JsonValueKind.Array;
            if (!hasCalls && !root.TryGetProperty("agentId", out _))
            {
                return null;
            }

            var calls = new List<RawToolCall>();
            if (hasCalls)
            {
                var index = 0;
                foreach (var c in callsElement.EnumerateArray())
                {
                    if (c.ValueKind == JsonValueKind.Object)
                    {
                        calls.Add(new RawToolCall(
                            index,
                            Int(c, "iteration") ?? 0,
                            Text(c, "toolName") ?? string.Empty,
                            (Text(c, "outcome") ?? "failed").ToLowerInvariant(),
                            Text(c, "arguments"),
                            Text(c, "result"),
                            Text(c, "calleeName")));
                    }

                    index++;
                }
            }

            return new RawAgentOutput(
                Text(root, "agentId"),
                Text(root, "agentVersionId"),
                Text(root, "agentName"),
                Int(root, "versionNumber"),
                Int(root, "iterationsUsed") ?? 0,
                Int(root, "toolCallCount") ?? calls.Count,
                Int(root, "refusedToolCalls") ?? calls.Count(c => c.Outcome == "refused"),
                Text(root, "turnText"),
                calls,
                ReadTree(root));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a Router step's recorded decision from its output JSON.</summary>
    /// <param name="outputJson">The step's raw output.</param>
    /// <returns>The decision, or null when the output is missing, is not an object or has no line (a Router that failed before deciding).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the output; a parse failure or a non-object is null.
    /// 2. Take line, reason, fallback, cause, fallbackLine and status as the Runner recorded them, and each drawn line's name, description and taken flag (at most 50, the Router's own limit).
    /// 3. Nothing is cleaned here: the service cleans every text through the redaction chain before it reaches a response.
    /// </remarks>
    public static RawRouterOutput? ReadRouterOutput(string? outputJson)
    {
        if (string.IsNullOrWhiteSpace(outputJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(outputJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "line") is not { } line)
            {
                return null;
            }

            var lines = new List<RawRouterLine>();
            if (root.TryGetProperty("lines", out var linesElement) && linesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var l in linesElement.EnumerateArray().Take(50))
                {
                    if (l.ValueKind == JsonValueKind.Object && Text(l, "name") is { } name)
                    {
                        lines.Add(new RawRouterLine(name, Text(l, "description"), l.TryGetProperty("taken", out var taken) && taken.ValueKind == JsonValueKind.True));
                    }
                }
            }

            return new RawRouterOutput(
                line,
                Text(root, "reason"),
                root.TryGetProperty("fallback", out var fallback) && fallback.ValueKind == JsonValueKind.True,
                Text(root, "cause"),
                Text(root, "fallbackLine"),
                Text(root, "status"),
                lines);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads an error code from a tool result: a "code", "errorCode" or "error_code" string made of letters, digits and _ . -. Works on cut (invalid JSON) text too.</summary>
    /// <param name="result">The raw result text.</param>
    /// <returns>The code, or null when none is found.</returns>
    public static string? ReadErrorCode(string? result)
    {
        if (string.IsNullOrEmpty(result))
        {
            return null;
        }

        try
        {
            var m = CodePattern.Match(result);
            if (m.Success)
            {
                return m.Groups["c"].Value;
            }

            var e = ErrorStringPattern.Match(result);
            return e.Success ? e.Groups["c"].Value : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds the run's issue list.
    /// </summary>
    /// <param name="facts">Every step visit, in any order.</param>
    /// <param name="clean">The cleaning chain; null means withheld. Every free text that did not come from this file goes through it.</param>
    /// <returns>Issues, Errors first, then Warnings, then Notes; within a severity, newest step first; at most 100.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the steps newest first so the "first occurrence" of a grouped issue is the latest one.
    /// 2. Refused and failed tool calls group by tool name plus code (the code in the result, else the outcome), counted over the run.
    /// 3. A failed step is its own issue with its category, cleaned message (500 cap) and a fix for the category.
    /// 4. The artifact store code groups into one Warning for the run.
    /// 5. A step whose raw input or output is over the inline limit (and tool calls whose text is) is a Note with the Show full action, grouped by node.
    /// Near-limit rule results are not reported: nothing records them today.
    /// </remarks>
    public static IReadOnlyList<RunIssue> BuildIssues(IReadOnlyList<RunStepFacts> facts, Func<string?, string?> clean)
    {
        var ordered = facts.OrderByDescending(f => f.StartedAt).ThenByDescending(f => f.Visit).ToList();
        var issues = new List<RunIssue>();

        var callGroups = new Dictionary<(string Tool, string Code, string Outcome), (RunStepFacts Step, RawToolCall Call, int Count)>();
        var callGroupOrder = new List<(string, string, string)>();
        var callOccurrences = new Dictionary<(string Tool, string Code, string Outcome), List<RunIssueOccurrence>>();
        var artifactOccurrences = new List<RunIssueOccurrence>();
        var artifactCount = 0;
        RunStepFacts? artifactFirst = null;
        int? artifactCall = null;
        var largeByNode = new Dictionary<(string Node, string Part), (RunStepFacts Step, int Count, int? Call)>();
        var largeOrder = new List<(string, string)>();
        var largeOccurrences = new Dictionary<(string Node, string Part), List<RunIssueOccurrence>>();

        foreach (var f in ordered)
        {
            if (f.State == RunNodeState.Failed)
            {
                var category = f.ErrorCategory ?? "STEP_FAILED";
                var message = clean(f.ErrorMessage);
                var text = string.IsNullOrEmpty(f.ErrorMessage)
                    ? $"Step \"{f.NodeId}\" failed."
                    : message is null ? $"Step \"{f.NodeId}\" failed (the message was withheld)." : $"Step \"{f.NodeId}\" failed: {Cut(message, 500)}";
                issues.Add(new RunIssue("Error", category, text, f.NodeId, f.Visit, null, "goToStep", FixFor(category), 1, new[] { new RunIssueOccurrence(f.NodeId, f.Visit, null) }));
            }

            var callIndexWithArtifact = default(int?);
            if (f.Agent is not null)
            {
                foreach (var c in f.Agent.Calls.AsEnumerable().Reverse())
                {
                    if (c.Outcome != "succeeded")
                    {
                        var code = ReadErrorCode(c.Result);
                        var key = (c.ToolName, code ?? c.Outcome, c.Outcome);
                        if (!callOccurrences.TryGetValue(key, out var occ))
                        {
                            callOccurrences[key] = occ = new List<RunIssueOccurrence>();
                        }

                        occ.Add(new RunIssueOccurrence(f.NodeId, f.Visit, c.Index));
                        if (callGroups.TryGetValue(key, out var existing))
                        {
                            callGroups[key] = (existing.Step, existing.Call, existing.Count + 1);
                        }
                        else
                        {
                            callGroups[key] = (f, c, 1);
                            callGroupOrder.Add(key);
                        }
                    }

                    if (f.ArtifactMissing && HasArtifactMarker(c.Result))
                    {
                        callIndexWithArtifact ??= c.Index;
                    }

                    if ((c.Arguments?.Length > ToolCallInlineLimit) || (c.Result?.Length > ToolCallInlineLimit))
                    {
                        AddLarge(largeByNode, largeOrder, largeOccurrences, f, "toolcall", c.Index);
                    }
                }
            }

            if (f.ArtifactMissing)
            {
                artifactCount++;
                artifactOccurrences.Add(new RunIssueOccurrence(f.NodeId, f.Visit, callIndexWithArtifact));
                if (artifactFirst is null)
                {
                    artifactFirst = f;
                    artifactCall = callIndexWithArtifact;
                }
            }

            if (f.InputJson?.Length > InlineLimit)
            {
                AddLarge(largeByNode, largeOrder, largeOccurrences, f, "input", null);
            }

            if (f.OutputJson?.Length > InlineLimit)
            {
                AddLarge(largeByNode, largeOrder, largeOccurrences, f, "output", null);
            }
        }

        foreach (var key in callGroupOrder)
        {
            var g = callGroups[key];
            // A delegate call is named by the called agent's display name ("the agent \"PO matcher\""), never by the generated tool name (that stays in the raw JSON only).
            var callee = string.IsNullOrWhiteSpace(g.Call.CalleeName) ? null : clean(g.Call.CalleeName);
            var tool = clean(g.Call.ToolName);
            var name = !string.IsNullOrWhiteSpace(callee) ? $"the agent \"{callee}\"" : string.IsNullOrWhiteSpace(tool) ? "a tool" : $"\"{tool}\"";
            var refused = g.Call.Outcome == "refused";
            var codeText = key.Item2 == key.Item3 ? string.Empty : $" ({SafeCode(key.Item2, clean)})";
            var times = g.Count == 1 ? "once" : $"{g.Count} times";
            var message = refused
                ? $"The agent was refused when it called {name}{codeText}, {times}."
                : $"The call to {name} failed{codeText}, {times}.";
            var fix = refused
                ? "The tool or action is not allowed for this agent right now. Check the tool's connection, its approval and the agent's limits in Agent Hub, or change the agent's instructions so it stops asking for it."
                : "Open the step and read the recorded result to see why the tool failed; if it keeps failing check the connection the tool uses.";
            issues.Add(new RunIssue("Error", SafeCode(key.Item2, clean) ?? key.Item3, message, g.Step.NodeId, g.Step.Visit, g.Call.Index, refused ? "howToFix" : "goToStep", fix, g.Count, Capped(callOccurrences[key])));
        }

        if (artifactFirst is not null)
        {
            var steps = artifactCount == 1 ? "1 step" : $"{artifactCount} steps";
            issues.Add(new RunIssue(
                "Warning",
                ArtifactStoreCode,
                $"Screenshots or extracted files were not saved: the artifact store is not configured ({steps}).",
                artifactFirst.NodeId,
                artifactFirst.Visit,
                artifactCall,
                "howToFix",
                "Ask an administrator to turn on the artifact store for the Agent Runner (set Artifacts:Backend to Local or S3), then run again.",
                artifactCount,
                Capped(artifactOccurrences)));
        }

        foreach (var key in largeOrder)
        {
            var g = largeByNode[key];
            var what = key.Item2 switch { "input" => "input", "output" => "output", _ => "tool call text" };
            issues.Add(new RunIssue(
                "Note",
                "OUTPUT_TOO_LARGE",
                $"The {what} of step \"{g.Step.NodeId}\" is larger than the inline limit, so only the start is shown. Use Show full to read all of it.",
                g.Step.NodeId,
                g.Step.Visit,
                g.Call,
                "showFull",
                null,
                g.Count,
                Capped(largeOccurrences[key])));
        }

        return issues
            .Select((issue, i) => (issue, i))
            .OrderBy(x => SeverityRank(x.issue.Severity))
            .ThenBy(x => x.i)
            .Select(x => x.issue)
            .Take(MaxIssues)
            .ToList();
    }

    /// <summary>Counts a large payload for a node, remembering the latest visit as the one the issue points at.</summary>
    private static void AddLarge(
        Dictionary<(string Node, string Part), (RunStepFacts Step, int Count, int? Call)> map, List<(string, string)> order,
        Dictionary<(string Node, string Part), List<RunIssueOccurrence>> occurrences, RunStepFacts step, string part, int? call)
    {
        var key = (step.NodeId, part);
        if (!occurrences.TryGetValue(key, out var occ))
        {
            occurrences[key] = occ = new List<RunIssueOccurrence>();
        }

        occ.Add(new RunIssueOccurrence(step.NodeId, step.Visit, call));
        if (map.TryGetValue(key, out var existing))
        {
            map[key] = (existing.Step, existing.Count + 1, existing.Call);
        }
        else
        {
            map[key] = (step, 1, call);
            order.Add(key);
        }
    }

    /// <summary>Keeps the first MaxOccurrences occurrences (they are collected newest first).</summary>
    private static IReadOnlyList<RunIssueOccurrence> Capped(List<RunIssueOccurrence> list) => list.Count <= MaxOccurrences ? list : list.GetRange(0, MaxOccurrences);

    /// <summary>Sort rank of a severity: Error, Warning, Note.</summary>
    private static int SeverityRank(string severity) => severity switch { "Error" => 0, "Warning" => 1, _ => 2 };

    /// <summary>Passes a code through the cleaning chain and drops it if the chain changed it (a code is never a secret).</summary>
    private static string? SafeCode(string code, Func<string?, string?> clean) => clean(code) == code ? code : null;

    /// <summary>Cuts text to a length, with an ellipsis.</summary>
    private static string Cut(string text, int max) => text.Length > max ? text[..max] + "..." : text;

    /// <summary>A plain-language fix for a failure category.</summary>
    /// <param name="category">Transient, ToolFailure, CredentialFailure, Validation or anything else.</param>
    private static string? FixFor(string category) => category switch
    {
        "Transient" => "Usually temporary. Run again; if it keeps happening, check the service the step calls.",
        "ToolFailure" => "The tool reported an error. Open the step to read it, then check the tool's settings and connection.",
        "CredentialFailure" => "The login the step used was not accepted. Check the connection's login and that it is approved.",
        "Validation" => "The step's settings or the data it received were not valid. Fix them and run again; this kind of failure is not retried.",
        _ => null,
    };

    /// <summary>Reads a string member, or an object or array member as its JSON text.</summary>
    private static string? Text(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p))
        {
            return null;
        }

        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => p.GetRawText(),
        };
    }

    /// <summary>Reads an integer member.</summary>
    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var l) ? l : null;

    private static decimal? Dec(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d) ? d : null;

    /// <summary>The most delegated calls read from an agent step's recorded tree (the Runner records at most 50; this is the Gateway's own bound).</summary>
    public const int MaxTreeCalls = 50;

    /// <summary>Reads the step's recorded "agentTree" (build-agents-as-tools): the capped summary of the delegated calls.</summary>
    /// <param name="root">The step output's root object.</param>
    /// <returns>The raw tree; null when the output has no agentTree object (an agent step without delegates).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only an object with a calls array counts; anything else is null (no tree).
    /// 2. Read at most MaxTreeCalls entries by their recorded names; an entry that is not an object or has no valid call id is skipped.
    /// 3. Nothing is cleaned here; the service cleans every text it returns.
    /// 4. Truncated is true when the recorded flag says so OR this clamp dropped entries.
    /// </remarks>
    private static RawAgentTree? ReadTree(JsonElement root)
    {
        if (!root.TryGetProperty("agentTree", out var tree) || tree.ValueKind != JsonValueKind.Object
            || !tree.TryGetProperty("calls", out var calls) || calls.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var items = new List<RawTreeCall>();
        var clamped = false;
        foreach (var c in calls.EnumerateArray())
        {
            if (items.Count >= MaxTreeCalls)
            {
                clamped = true;
                break;
            }

            if (c.ValueKind != JsonValueKind.Object || !Guid.TryParse(Text(c, "callId"), out var callId))
            {
                continue;
            }

            Guid? parent = Guid.TryParse(Text(c, "parentCallId"), out var p) ? p : null;
            items.Add(new RawTreeCall(
                callId, parent, Text(c, "agentName"), Int(c, "versionNumber") ?? 0, Text(c, "kind") ?? string.Empty, Int(c, "depth") ?? 0,
                Text(c, "state") ?? string.Empty, Text(c, "refusalCode"), Long(c, "inputTokens") ?? 0, Long(c, "outputTokens") ?? 0, Dec(c, "costUsd") ?? 0m, Long(c, "durationMs") ?? 0));
        }

        var truncated = tree.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True;
        return new RawAgentTree(items, truncated || clamped);
    }
}
