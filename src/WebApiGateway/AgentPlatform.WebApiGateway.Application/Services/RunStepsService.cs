// File: RunStepsService.cs
// Builds the run readability read models (build-run-readability, phase A): the paged Steps tab with the run's
// issues and header totals, and the full-payload texts behind "Show full". It composes what already exists:
// the reconciled run (IWorkflowRunReader, which is also the tenant check), the engine history read ONCE
// (IRunTraceSource, parsed once by RunHistoryParser.ExtractAllSteps), the run's whole cost ledger read ONCE
// (IRunLedgerReader) and the shared cleaning chain (RunPayloadCleaner: mask secrets, strip URL queries, redact,
// strip again). No I/O of its own, so it is unit-tested with fakes.
//
// Safety rules, the same as the step drawer's (RunStepDetailsService):
//   * every text that leaves goes through the cleaning chain BEFORE it is cut, and a text the chain cannot
//     handle is withheld (null with a withheld flag), never shown raw;
//   * the text filter searches only cleaned text, so a search cannot be used to probe for a masked value;
//   * the tenant comes from validated claims; a foreign or unknown run raises the same RunNotFoundException
//     as a missing one, and an unknown step, call or part returns null (the controller answers one fixed 404).
//
// Size caps (per field, each with its own truncated flag): step input and output 16,000 characters, tool call
// arguments and result 4,000, error message 500, result line 200. The payload routes apply no cap. The Runner
// itself records each tool call's arguments and result cut at 2,000 characters (execution is unchanged), which
// is reported as recordedTruncated.
//
// USAGE PER VISIT follows RunStepDetailsService: a visit owns the ledger rows recorded from its first attempt's
// start to its last attempt's end (no upper bound while it still runs), because visits of one node never overlap.

using System.Text;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IRunStepsService"/>.</summary>
public sealed class RunStepsService : IRunStepsService
{
    /// <summary>Cap of a step's input or output in a page item, in characters.</summary>
    public const int MaxStepPayloadLength = 16_000;

    /// <summary>Cap of a tool call's arguments or result in a page item, in characters.</summary>
    public const int MaxToolCallTextLength = 4_000;

    /// <summary>The kind names the steps route accepts in its kind filter.</summary>
    public static IReadOnlyList<string> KindNames => RunStepsAnalysis.Kinds;

    private const int MaxErrorLength = 500;
    private const int MaxResultLineLength = 200;
    private const int MaxNodeIdLength = 200;

    private readonly IWorkflowRunReader _runReader;
    private readonly IRunTraceSource _traceSource;
    private readonly IRunLedgerReader _ledgerReader;
    private readonly IRunPayloadRedactor _redactor;
    private readonly IRunSecretMaskerFactory _maskerFactory;
    private readonly TimeProvider _clock;

    /// <summary>Creates the service over its ports.</summary>
    /// <param name="runReader">Reads the run (tenant-checked).</param>
    /// <param name="traceSource">Engine history.</param>
    /// <param name="ledgerReader">The run's cost ledger.</param>
    /// <param name="redactor">Redacts payloads and messages (spec section 22, "Redaction").</param>
    /// <param name="maskerFactory">Builds the per-run secret masker.</param>
    /// <param name="clock">The clock for "run duration so far"; the system clock when not supplied.</param>
    public RunStepsService(
        IWorkflowRunReader runReader, IRunTraceSource traceSource, IRunLedgerReader ledgerReader, IRunPayloadRedactor redactor, IRunSecretMaskerFactory maskerFactory, TimeProvider? clock = null)
    {
        _runReader = runReader;
        _traceSource = traceSource;
        _ledgerReader = ledgerReader;
        _redactor = redactor;
        _maskerFactory = maskerFactory;
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the run (the tenant check), then the history once, and parse every step visit in one pass; add steps only the run's output reports.
    /// 2. Read the run's ledger once, naming the node ids so the reader can attribute rows; build the secret masker from the history.
    /// 3. Build the issues and totals over ALL steps (not just the page).
    /// 4. Filter (problems, kind, text over cleaned fields), sort newest first, count, then cut the page.
    /// 5. Only for the page's steps: clean and cap input, output, error, result line, and the agent's tool calls (newest first).
    /// </remarks>
    public async Task<RunStepsPage> GetStepsAsync(RunId runId, TenantId tenantId, RunStepsQuery query, CancellationToken cancellationToken = default)
    {
        var run = await _runReader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        var trace = await _traceSource.GetTraceAsync(runId, cancellationToken).ConfigureAwait(false);
        var facts = RunStepsAnalysis.BuildFacts(RunHistoryParser.ExtractAllSteps(trace.HistoryJson), RunHistoryParser.ParseInlineSteps(run.OutputPayloadJson));
        var masker = await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);
        var ledger = await _ledgerReader.ReadRunAsync(runId, tenantId, facts.Select(f => f.NodeId).Distinct().ToList(), cancellationToken).ConfigureAwait(false);

        var terminal = run.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled;
        string? Clean(string? text) => RunPayloadCleaner.Clean(text, masker, _redactor);

        var totals = new RunStepsTotals(
            facts.Count,
            facts.Count(f => f.Kind == "Agent"),
            ledger.TotalCalls,
            ledger.TotalCostUsd,
            RunDurationMs(trace.EngineStartedAt ?? run.StartedAt, trace.EngineCompletedAt ?? run.CompletedAt, terminal));
        var issues = RunStepsAnalysis.BuildIssues(facts, Clean);

        IEnumerable<RunStepFacts> selected = facts;
        if (query.ProblemsOnly)
        {
            selected = selected.Where(f => f.HasProblems);
        }

        if (query.Kind is not null)
        {
            selected = selected.Where(f => string.Equals(f.Kind, query.Kind, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var needle = query.Text.Trim();
            selected = selected.Where(f => SearchText(f, Clean).Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        var matching = selected
            .OrderByDescending(f => f.StartedAt)
            .ThenByDescending(f => f.Visit)
            .ThenBy(f => f.NodeId, StringComparer.Ordinal)
            .ToList();
        var pageFacts = matching.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();
        var items = pageFacts.Select(f => ToItem(f, ledger, Clean, masker)).ToList();

        return new RunStepsPage(terminal, totals, issues, items, query.Page, query.PageSize, matching.Count);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the run (tenant check) and reject an empty or implausibly long node id or a visit below 1, after the run check so they cost the same.
    /// 2. Find the step visit (history, else the run's own inline steps); unknown gives null.
    /// 3. Pick the raw part ("input" or "output"; anything else gives null) and clean it; no cut.
    /// </remarks>
    public async Task<RunPayloadText?> GetStepPayloadAsync(RunId runId, TenantId tenantId, string nodeId, int visit, string part, CancellationToken cancellationToken = default)
    {
        var run = await _runReader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        if (visit < 1 || string.IsNullOrWhiteSpace(nodeId) || nodeId.Length > MaxNodeIdLength)
        {
            return null;
        }

        var trace = await _traceSource.GetTraceAsync(runId, cancellationToken).ConfigureAwait(false);
        var parsed = RunHistoryParser.ExtractStep(trace.HistoryJson, nodeId, visit);
        if (parsed is null && !RunHistoryParser.ParseInlineSteps(run.OutputPayloadJson).Any(s => s.NodeId == nodeId && s.Visit == visit))
        {
            return null;
        }

        string? raw;
        switch (part)
        {
            case "input":
                raw = parsed?.InputJson;
                break;
            case "output":
                raw = parsed?.OutputJson;
                break;
            default:
                return null;
        }

        var masker = await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);
        return ToPayload(raw, masker);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the run (tenant check) and reject a bad node id, visit or index after it.
    /// 2. Find the step visit's recorded agent output; no such step, no tool calls or an index outside them gives null.
    /// 3. Pick the raw part ("arguments" or "result"; anything else gives null) and clean it; no cut.
    /// </remarks>
    public async Task<RunPayloadText?> GetToolCallPayloadAsync(RunId runId, TenantId tenantId, string nodeId, int visit, int index, string part, CancellationToken cancellationToken = default)
    {
        await _runReader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        if (visit < 1 || index < 0 || string.IsNullOrWhiteSpace(nodeId) || nodeId.Length > MaxNodeIdLength)
        {
            return null;
        }

        var trace = await _traceSource.GetTraceAsync(runId, cancellationToken).ConfigureAwait(false);
        var agent = RunStepsAnalysis.ReadAgentOutput(RunHistoryParser.ExtractStep(trace.HistoryJson, nodeId, visit)?.OutputJson);
        var call = agent?.Calls.FirstOrDefault(c => c.Index == index);
        if (call is null)
        {
            return null;
        }

        string? raw;
        switch (part)
        {
            case "arguments":
                raw = call.Arguments;
                break;
            case "result":
                raw = call.Result;
                break;
            default:
                return null;
        }

        var masker = await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);
        return ToPayload(raw, masker);
    }

    /// <summary>Cleans a payload without cutting it.</summary>
    /// <param name="raw">The raw text.</param>
    /// <param name="masker">The run's secret masker.</param>
    /// <returns>The full cleaned text; withheld when a stage failed.</returns>
    private RunPayloadText ToPayload(string? raw, IRunSecretMasker masker)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return new RunPayloadText(null, false);
        }

        var cleaned = RunPayloadCleaner.Clean(raw, masker, _redactor);
        return cleaned is null ? new RunPayloadText(null, true) : new RunPayloadText(cleaned, false);
    }

    /// <summary>Run duration in milliseconds: start to end, or to now while the run is not finished; 0 when the start is unknown.</summary>
    /// <param name="startedAt">When the run started.</param>
    /// <param name="completedAt">When it finished.</param>
    /// <param name="terminal">True when the run is finished.</param>
    private long RunDurationMs(DateTime? startedAt, DateTime? completedAt, bool terminal)
    {
        if (startedAt is not { } start)
        {
            return 0;
        }

        var end = completedAt ?? (terminal ? start : _clock.GetUtcNow().UtcDateTime);
        return Math.Max(0, (long)(end - start).TotalMilliseconds);
    }

    /// <summary>The cleaned text a free-text filter searches: node id, type, kind, result line, error and the agent's name and tool names.</summary>
    /// <param name="f">The step.</param>
    /// <param name="clean">The cleaning chain.</param>
    private static string SearchText(RunStepFacts f, Func<string?, string?> clean)
    {
        var sb = new StringBuilder();
        sb.Append(f.NodeId).Append(' ').Append(f.NodeType).Append(' ').Append(f.Kind).Append(' ').Append(ResultLine(f, clean)).Append(' ').Append(clean(f.ErrorMessage));
        if (f.Agent is { } a)
        {
            sb.Append(' ').Append(clean(a.AgentName));
            foreach (var c in a.Calls)
            {
                sb.Append(' ').Append(clean(c.ToolName));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// The one-line result of a step, cleaned: the agent's turn text, else the timeline summary, else the start of the output.
    /// </summary>
    /// <param name="f">The step.</param>
    /// <param name="clean">The cleaning chain.</param>
    /// <returns>At most 200 characters on one line; null when the step has nothing to say or the text was withheld.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Reuse the cached value when it was computed (a text search computes it for every step).
    /// 2. Pick the first non-empty raw source, clean the WHOLE of it, then collapse whitespace to single spaces and cut.
    /// </remarks>
    private static string? ResultLine(RunStepFacts f, Func<string?, string?> clean)
    {
        if (f.ResultLineDone)
        {
            return f.ResultLineCache;
        }

        var source = new[] { f.Agent?.TurnText, f.Summary, f.OutputJson }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        string? line = null;
        if (source is not null)
        {
            var cleaned = clean(source);
            if (cleaned is not null)
            {
                var collapsed = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                line = collapsed.Length > MaxResultLineLength ? collapsed[..(MaxResultLineLength - 3)] + "..." : collapsed;
            }
        }

        f.ResultLineCache = line;
        f.ResultLineDone = true;
        return line;
    }

    /// <summary>Builds one cleaned, capped page item.</summary>
    /// <param name="f">The step.</param>
    /// <param name="ledger">The run's ledger.</param>
    /// <param name="clean">The cleaning chain.</param>
    /// <param name="masker">The run's secret masker (for withheld properties).</param>
    private static RunStepItem ToItem(RunStepFacts f, RunLedger ledger, Func<string?, string?> clean, IRunSecretMasker masker)
    {
        var (input, inputTruncated, inputWithheld) = CleanAndCut(f.InputJson, MaxStepPayloadLength, clean);
        var (output, outputTruncated, outputWithheld) = CleanAndCut(f.OutputJson, MaxStepPayloadLength, clean);
        var (usageRecorded, model) = ModelOf(f, ledger);
        var error = clean(f.ErrorMessage);
        return new RunStepItem(
            f.NodeId,
            f.Visit,
            f.NodeType,
            f.Kind,
            f.State.ToString(),
            f.State.ToString(),
            f.HasProblems,
            f.StartedAt,
            f.CompletedAt,
            f.CompletedAt is { } done ? Math.Max(0, (long)(done - f.StartedAt).TotalMilliseconds) : null,
            f.Attempts,
            f.MaxAttempts,
            f.ErrorCategory,
            error is { Length: > MaxErrorLength } ? error[..MaxErrorLength] + "..." : error,
            ResultLine(f, clean),
            model,
            usageRecorded,
            input,
            inputTruncated,
            inputWithheld,
            output,
            outputTruncated,
            outputWithheld,
            masker.FindWithheldProperties(f.InputJson),
            f.Agent is null ? null : ToAgent(f.Agent, clean),
            f.Router is null ? null : ToRouter(f.Router, clean));
    }

    /// <summary>Builds the Router part: the line taken and why, cleaned and cut.</summary>
    /// <param name="r">The recorded decision.</param>
    /// <param name="clean">The cleaning chain; a text it withholds is shown as null.</param>
    /// <remarks>
    /// Steps:
    /// 1. Clean the line, reason, cause, fallback line and each line's name and description through the same chain every step text uses (secret masking and redaction).
    /// 2. Cut the reason and descriptions at 1,000 characters, the cause at 300: the reason is model output and is treated as untrusted text.
    /// </remarks>
    private static RunStepRouter ToRouter(RawRouterOutput r, Func<string?, string?> clean)
    {
        static string? Cut(string? text, int max) => text is { Length: > 0 } && text.Length > max ? text[..max] : text;
        return new RunStepRouter(
            Cut(clean(r.Line), 64) ?? string.Empty,
            Cut(clean(r.Reason), 1000),
            r.Fallback,
            Cut(clean(r.Cause), 300),
            Cut(clean(r.FallbackLine), 64),
            Cut(clean(r.Status), 32),
            r.Lines.Select(l => new RunStepRouterLine(Cut(clean(l.Name), 64) ?? string.Empty, Cut(clean(l.Description), 1000), l.Taken)).ToList());
    }

    /// <summary>Builds the agent part: identity, counts and the tool calls newest first.</summary>
    /// <param name="a">The recorded agent output.</param>
    /// <param name="clean">The cleaning chain.</param>
    private static RunStepAgent ToAgent(RawAgentOutput a, Func<string?, string?> clean) =>
        new(
            a.AgentId,
            a.AgentVersionId,
            clean(a.AgentName),
            a.VersionNumber,
            a.IterationsUsed,
            a.ToolCallCount,
            a.RefusedToolCalls,
            a.Calls.Reverse().Select(c =>
            {
                var (arguments, argumentsTruncated, argumentsWithheld) = CleanAndCut(c.Arguments, MaxToolCallTextLength, clean);
                var (result, resultTruncated, resultWithheld) = CleanAndCut(c.Result, MaxToolCallTextLength, clean);
                string? code = null;
                if (c.Outcome != "succeeded")
                {
                    code = ReadCode(c.Result, clean);
                }
                else if (RunStepsAnalysis.HasArtifactMarker(c.Result))
                {
                    code = RunStepsAnalysis.ArtifactStoreCode;
                }

                return new RunStepToolCall(
                    c.Index,
                    c.Iteration,
                    clean(c.ToolName) ?? string.Empty,
                    c.Outcome,
                    code,
                    arguments,
                    argumentsTruncated,
                    argumentsWithheld,
                    result,
                    resultTruncated,
                    resultWithheld,
                    RawToolCall.WasCutByRunner(c.Arguments) || RawToolCall.WasCutByRunner(c.Result),
                    Array.Empty<RunStepToolCall>(),
                    clean(c.CalleeName));
            }).ToList(),
            ToTree(a.Tree, clean));

    /// <summary>Builds the delegation tree of an agent step from its recorded output (build-agents-as-tools).</summary>
    /// <param name="tree">The raw tree, or null when the agent has no delegates.</param>
    /// <param name="clean">The cleaning chain.</param>
    /// <returns>The cleaned tree, or null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No recorded tree is no tree (a step without delegates carries none).
    /// 2. The callee name goes through the cleaning chain (null when withheld). Kind and refusal code are NOT checked against a vocabulary: each is kept only if the chain leaves it unchanged (so no secret or redacted text passes), otherwise dropped (fail closed).
    /// 3. State IS checked against an allow-list (completed, failed, refused); anything else, or null, becomes "unknown".
    /// 4. Numbers and ids are copied as typed values.
    /// </remarks>
    private static RunStepAgentTree? ToTree(RawAgentTree? tree, Func<string?, string?> clean)
    {
        if (tree is null)
        {
            return null;
        }

        string? Safe(string? value) => value is not null && clean(value) == value ? value : null;
        return new RunStepAgentTree(
            tree.Calls.Select(t => new RunStepTreeCall(
                t.CallId, t.ParentCallId, clean(t.AgentName), t.VersionNumber, Safe(t.Kind) ?? string.Empty, t.Depth, StateOf(t.State), Safe(t.RefusalCode), t.InputTokens, t.OutputTokens, t.CostUsd, t.DurationMs)).ToList(),
            tree.Truncated);
    }

    /// <summary>The states a recorded tree call may show.</summary>
    private static readonly HashSet<string> TreeStates = new(StringComparer.Ordinal) { "completed", "failed", "refused" };

    /// <summary>Allow-list check of a recorded tree call state.</summary>
    /// <param name="state">The recorded state, or null.</param>
    /// <returns>The state when it is one of completed, failed, refused; otherwise "unknown".</returns>
    private static string StateOf(string? state) => state is not null && TreeStates.Contains(state) ? state : "unknown";

    /// <summary>Reads a code from a result and drops it if the cleaning chain would change it.</summary>
    private static string? ReadCode(string? result, Func<string?, string?> clean)
    {
        var code = RunStepsAnalysis.ReadErrorCode(result);
        return code is not null && clean(code) == code ? code : null;
    }

    /// <summary>Cleans a text, then cuts it.</summary>
    /// <param name="raw">The raw text.</param>
    /// <param name="max">The cap in characters.</param>
    /// <param name="clean">The cleaning chain.</param>
    /// <returns>The shown text, whether it was cut, and whether it was withheld because cleaning failed.</returns>
    private static (string? Text, bool Truncated, bool Withheld) CleanAndCut(string? raw, int max, Func<string?, string?> clean)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return (null, false, false);
        }

        var cleaned = clean(raw);
        if (cleaned is null)
        {
            return (null, false, true);
        }

        return cleaned.Length > max ? (cleaned[..max], true, false) : (cleaned, false, false);
    }

    /// <summary>
    /// The model usage of one step visit from the run's ledger, by the time-window rule.
    /// </summary>
    /// <param name="f">The step.</param>
    /// <param name="ledger">The run's ledger.</param>
    /// <returns>Whether usage is known, and the usage (null when no calls were recorded in the window).</returns>
    private static (bool UsageRecorded, RunStepModel? Model) ModelOf(RunStepFacts f, RunLedger ledger)
    {
        var rows = ledger.Rows.Where(r => r.NodeId == f.NodeId && r.RecordedAt >= f.StartedAt && (f.CompletedAt is null || r.RecordedAt <= f.CompletedAt)).ToList();
        if (rows.Count > 0)
        {
            return (true, new RunStepModel(rows.Count, rows.Sum(r => (long)r.PromptTokens), rows.Sum(r => (long)r.CompletionTokens), rows.Sum(r => r.CostUsd),
                rows.Sum(r => (long)r.CacheReadTokens), rows.Sum(r => (long)r.CacheWriteTokens)));
        }

        return (!ledger.HasUnattributedRows, null);
    }
}
