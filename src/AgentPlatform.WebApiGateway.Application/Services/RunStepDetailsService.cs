// File: RunStepDetailsService.cs
// Builds one run step's details (GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N). It composes three
// things that already exist: the reconciled run (IWorkflowRunReader, which is also the tenant check),
// the engine history (IRunTraceSource, read by RunHistoryParser.ExtractStep for the step's input,
// output and attempts) and the cost ledger (IRunStepUsageReader, for the step's own LLM calls).
// Holds no I/O of its own, so it is unit-tested with fakes and exercised for real by the Gateway
// integration tests.
//
// Safety rules enforced here, because this is the one place that puts whole payloads on screen:
//   * secret asset values are masked out first (IRunSecretMasker), and web address query strings are removed
//     after redaction (RunUrlQueryRemover) - see build-asset-secrets;
//   * every payload and error message goes through IRunPayloadRedactor BEFORE it is cut (so a secret
//     is never split by the cut into something no pattern recognises), and a field the redactor
//     cannot handle is withheld, never shown raw (fail closed);
//   * payloads are cut at MaxPayloadLength characters and the response says so;
//   * the tenant comes from the caller's validated claims; a foreign or unknown run raises the same
//     RunNotFoundException as a missing one, and a step the run does not have returns null.
//
// USAGE PER VISIT. A node that runs more than once in a run (a loop, a for-each) writes all its ledger
// rows under the same node key, so the rows are split by time: a visit owns the rows recorded from
// its first attempt's start up to its last attempt's end (no upper bound while it is still running).
// Visits of one node never overlap in time because the orchestration runs them one after another, so
// each row belongs to exactly one visit. Rows from every attempt of a retried step belong to that visit.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IRunStepDetailsService"/>.</summary>
public sealed class RunStepDetailsService : IRunStepDetailsService
{
    /// <summary>The longest payload text returned, in characters; longer payloads are cut and flagged.</summary>
    public const int MaxPayloadLength = 8_000;

    /// <summary>Failure text can include stack traces; cap what the drawer is sent, as the timeline does.</summary>
    private const int MaxErrorLength = 500;

    /// <summary>The longest node id accepted; anything longer cannot be a real node of a graph and is treated as unknown.</summary>
    private const int MaxNodeIdLength = 200;

    private readonly IWorkflowRunReader _runReader;
    private readonly IRunTraceSource _traceSource;
    private readonly IRunStepUsageReader _usageReader;
    private readonly IRunPayloadRedactor _redactor;
    private readonly IRunSecretMaskerFactory _maskerFactory;

    /// <summary>Creates the service over its ports.</summary>
    /// <param name="runReader">Reads the run (tenant-checked).</param>
    /// <param name="traceSource">Engine history.</param>
    /// <param name="usageReader">The cost ledger rows of a step.</param>
    /// <param name="redactor">Redacts payloads and error messages (spec section 22, "Redaction").</param>
    /// <param name="maskerFactory">Builds the per-run secret masker (build-asset-secrets).</param>
    public RunStepDetailsService(IWorkflowRunReader runReader, IRunTraceSource traceSource, IRunStepUsageReader usageReader, IRunPayloadRedactor redactor, IRunSecretMaskerFactory maskerFactory)
    {
        _maskerFactory = maskerFactory;
        _runReader = runReader;
        _traceSource = traceSource;
        _usageReader = usageReader;
        _redactor = redactor;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the run through IWorkflowRunReader: this is the tenant check and throws for a run the caller does not own.
    /// 2. Reject (null) a visit below 1 or a node id that is empty or implausibly long, after the run check so a bad id and a missing run cost the same.
    /// 3. Read the history and extract the step visit. When history has no activity for it, fall back to a step the run's
    ///    own output reports (orchestration-level nodes such as a wait or for-each leave no activity): it has timing
    ///    and outcome but no payloads. When neither knows the step, return null.
    /// 4. Build the run's secret masker from the history (the recorded asset snapshot plus the names secret now). Then, for the input and
    ///    output: mask secret values, redact, remove URL query strings, cut; each attempt's error message goes through the same chain
    ///    (without the cut). The input's top-level properties that are wholly a secret value are listed in WithheldProperties.
    /// 5. Ask the ledger for the step's calls in its time window and decide between "no LLM calls" and "not recorded".
    /// </remarks>
    public async Task<RunStepDetails?> GetStepDetailsAsync(RunId runId, TenantId tenantId, string nodeId, int visit, CancellationToken cancellationToken = default)
    {
        var run = await _runReader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        if (visit < 1 || string.IsNullOrWhiteSpace(nodeId) || nodeId.Length > MaxNodeIdLength)
        {
            return null;
        }

        var trace = await _traceSource.GetTraceAsync(runId, cancellationToken).ConfigureAwait(false);
        var parsed = RunHistoryParser.ExtractStep(trace.HistoryJson, nodeId, visit)
            ?? FromInlineStep(run.OutputPayloadJson, nodeId, visit);
        if (parsed is null)
        {
            return null;
        }

        var first = parsed.Attempts[0];
        var last = parsed.Attempts[^1];
        var finished = last.State is RunNodeState.Succeeded or RunNodeState.Failed;
        var completedAt = finished ? last.CompletedAt : null;

        var masker = await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);
        var withheldProperties = masker.FindWithheldProperties(parsed.InputJson);
        var (input, inputTruncated, inputWithheld) = Prepare(parsed.InputJson, masker);
        var (output, outputTruncated, outputWithheld) = Prepare(parsed.OutputJson, masker);

        var ledger = await _usageReader.ReadAsync(runId, tenantId, nodeId, first.StartedAt, completedAt, cancellationToken).ConfigureAwait(false);
        var (usageRecorded, usage) = DescribeUsage(ledger);

        return new RunStepDetails(
            runId.ToString(),
            nodeId,
            visit,
            parsed.NodeType,
            last.State.ToString(),
            first.StartedAt,
            completedAt,
            input,
            inputTruncated,
            inputWithheld,
            output,
            outputTruncated,
            outputWithheld,
            parsed.Attempts.Select(a => new StepAttempt(
                a.Attempt, a.MaxAttempts, a.StartedAt, a.CompletedAt, a.State.ToString(), a.ErrorCategory, CutError(Clean(a.ErrorMessage, masker)))).ToList(),
            usageRecorded,
            usage,
            withheldProperties);
    }

    /// <summary>
    /// Decides what the ledger result means for the response.
    /// </summary>
    /// <param name="ledger">The rows found for the step.</param>
    /// <returns>
    /// Calls found: recorded, with usage. No calls but the run has rows with no node: NOT recorded (those rows
    /// predate node keys, so this step's calls, if any, cannot be told apart). No calls and no such rows: recorded,
    /// with null usage, meaning the step made no LLM calls.
    /// </returns>
    private static (bool UsageRecorded, StepUsage? Usage) DescribeUsage(StepUsageLedger ledger)
    {
        if (ledger.CallCount > 0)
        {
            return (true, new StepUsage(ledger.Calls, ledger.CallCount, ledger.TotalPromptTokens, ledger.TotalCompletionTokens, ledger.TotalCostUsd));
        }

        return (!ledger.RunHasUnattributedRows, null);
    }

    /// <summary>
    /// Redacts a payload, then cuts it.
    /// </summary>
    /// <param name="payloadJson">The raw payload, or null.</param>
    /// <returns>The shown text, whether it was cut, and whether it was withheld because redaction failed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Nothing to show for a null or empty payload.
    /// 2. Mask secret asset values, redact (key based, then the shared text filter), then remove URL query strings
    ///    (also once before redaction, see Clean).
    ///    A null result at any stage for a non-empty payload means that stage failed: withhold it.
    /// 3. Cut the cleaned text at MaxPayloadLength and flag it.
    /// </remarks>
    private (string? Text, bool Truncated, bool Withheld) Prepare(string? payloadJson, IRunSecretMasker masker)
    {
        if (string.IsNullOrEmpty(payloadJson))
        {
            return (null, false, false);
        }

        var redacted = Clean(payloadJson, masker);
        if (redacted is null)
        {
            return (null, false, true);
        }

        return redacted.Length > MaxPayloadLength ? (redacted[..MaxPayloadLength], true, false) : (redacted, false, false);
    }

    /// <summary>The cleaning chain every shown string goes through, in this order: secret masking, redaction, URL query removal (plus an early URL pass, below). Null means a stage failed (withhold).</summary>
    /// <param name="text">The raw text, or null.</param>
    /// <param name="masker">The run's secret masker.</param>
    private string? Clean(string? text, IRunSecretMasker masker)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        // URL removal runs once before the redactor as well as after it: the redactor's email pattern would otherwise
        // turn "https://user:pass@host/p" into "https://user:[REDACTED_EMAIL]/p" and leave the user name behind. It is
        // idempotent, so the required final pass (after redaction, before the cut) is unchanged.
        var masked = masker.Mask(text);
        var stripped = masked is null ? null : RunUrlQueryRemover.Strip(masked);
        var redacted = stripped is null ? null : _redactor.Redact(stripped);
        return redacted is null ? null : RunUrlQueryRemover.Strip(redacted);
    }

    /// <summary>Caps an error message after redaction.</summary>
    /// <param name="message">The redacted message, or null.</param>
    private static string? CutError(string? message) =>
        message is { Length: > MaxErrorLength } ? message[..MaxErrorLength] + "..." : message;

    /// <summary>Builds step history for an orchestration-level node from the run's own output (timing and outcome only, no payloads, one attempt).</summary>
    /// <param name="outputPayloadJson">The run's (already redacted) output.</param>
    /// <param name="nodeId">The node id.</param>
    /// <param name="visit">The visit.</param>
    /// <returns>The step history, or null when the output reports no such step.</returns>
    private static ParsedStepHistory? FromInlineStep(string? outputPayloadJson, string nodeId, int visit)
    {
        var step = RunHistoryParser.ParseInlineSteps(outputPayloadJson).FirstOrDefault(s => s.NodeId == nodeId && s.Visit == visit);
        if (step is null)
        {
            return null;
        }

        var attempt = new ParsedStepAttempt(1, null, step.StartedAt, step.CompletedAt, step.State, step.ErrorCategory, step.ErrorMessage);
        return new ParsedStepHistory(step.NodeType, null, null, new[] { attempt });
    }
}
