// File: RunTimelineService.cs
// Composes the run's reconciled status (IWorkflowRunReader, which also enforces tenant ownership
// and throws RunNotFoundException for another tenant's run), the engine history (IRunTraceSource,
// interpreted by RunHistoryParser) and, only when a node is actually paused on a person, the
// pending approval (IRunApprovalWaitReader). Holds no I/O of its own, so it is unit-tested with fakes.

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IRunTimelineService"/>.</summary>
public sealed class RunTimelineService : IRunTimelineService
{
    /// <summary>Failure text from the engine can include stack traces; cap what Studio is sent.</summary>
    private const int MaxReasonLength = 500;

    private readonly IWorkflowRunReader _runReader;
    private readonly IRunTraceSource _traceSource;
    private readonly IRunApprovalWaitReader _approvalReader;
    private readonly IRunPayloadRedactor _redactor;
    private readonly IRunSecretMaskerFactory _maskerFactory;

    /// <summary>Creates the service over its ports.</summary>
    /// <param name="runReader">Reads the run (tenant-checked).</param>
    /// <param name="traceSource">Engine history.</param>
    /// <param name="approvalReader">The pending approval, if any.</param>
    /// <param name="redactor">Redacts node summaries and error messages (spec section 22, "Redaction").</param>
    /// <param name="maskerFactory">Builds the per-run secret masker (build-asset-secrets); the history is already in hand here.</param>
    public RunTimelineService(IWorkflowRunReader runReader, IRunTraceSource traceSource, IRunApprovalWaitReader approvalReader, IRunPayloadRedactor redactor, IRunSecretMaskerFactory maskerFactory)
    {
        _maskerFactory = maskerFactory;
        _runReader = runReader;
        _traceSource = traceSource;
        _approvalReader = approvalReader;
        _redactor = redactor;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the run through IWorkflowRunReader - this is the tenant check; it throws for a run the caller does not own.
    /// 2. Read and parse the engine history into node steps.
    /// 3. Derive the run-level outcome: a Completed orchestration carries a WorkflowRunOutput whose
    ///    Succeeded flag says whether the WORKFLOW succeeded (a workflow that ends on a failed node is
    ///    still a Completed orchestration); a Failed orchestration crashed and carries the engine's text.
    /// 4. If a step is paused on an approval, attach the pending approval row (assignee + SLA).
    /// 5. Mask secret asset values (build-asset-secrets), then redact, the outcome summary and every node's summary and error message before returning
    ///    (fail closed: a field that cannot be redacted is null). The run's own output and input arrive
    ///    already redacted from the reader.
    /// </remarks>
    public async Task<RunTimeline> GetTimelineAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var run = await _runReader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        var trace = await _traceSource.GetTraceAsync(runId, cancellationToken).ConfigureAwait(false);
        var parsed = RunHistoryParser.Parse(trace.HistoryJson);
        var masker = await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);

        var terminal = run.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled;
        var (outcome, summary, finalNode) = DeriveOutcome(run, trace);

        RunApprovalWait? approval = null;
        if (!terminal && parsed.Nodes.Any(n => n.State == RunNodeState.WaitingOnApproval))
        {
            approval = await _approvalReader.GetPendingAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        }

        return new RunTimeline(
            runId.ToString(),
            run.Status.ToString(),
            terminal,
            outcome,
            MaskAndRedact(summary, masker),
            finalNode,
            // The persisted times are when the Gateway first OBSERVED each status, which for a short
            // run is the same read for both (a false "took 0 ms"). The engine knows the real ones.
            trace.EngineStartedAt ?? run.StartedAt,
            trace.EngineCompletedAt ?? run.CompletedAt,
            RedactSteps(WithInlineSteps(parsed.Nodes, run.OutputPayloadJson), masker),
            approval,
            terminal ? null : parsed.WaitingUntilUtc,
            HistoryAvailable: trace.HistoryJson is not null,
            Details: run.Details,
            Failure: run.Failure);
    }

    /// <summary>Returns the steps with their free-text fields (summary, error message) redacted.</summary>
    /// <param name="steps">The raw steps.</param>
    /// <param name="masker">The run's secret masker.</param>
    private IReadOnlyList<RunNodeStep> RedactSteps(IReadOnlyList<RunNodeStep> steps, IRunSecretMasker masker) =>
        steps.Select(n => n with { Summary = MaskAndRedact(n.Summary, masker), ErrorMessage = MaskAndRedact(n.ErrorMessage, masker) }).ToList();

    /// <summary>Masks secret values, then redacts; null (withhold) when either stage fails.</summary>
    /// <param name="text">The text, or null.</param>
    /// <param name="masker">The run's secret masker.</param>
    private string? MaskAndRedact(string? text, IRunSecretMasker masker)
    {
        var masked = masker.Mask(text);
        return masked is null && !string.IsNullOrEmpty(text) ? null : _redactor.Redact(masked);
    }

    /// <summary>Merges the steps only the run's output reports into the activity steps, in time order. A stable sort keeps same-instant steps in recorded order.</summary>
    private static IReadOnlyList<RunNodeStep> WithInlineSteps(IReadOnlyList<RunNodeStep> activitySteps, string? outputPayloadJson)
    {
        var inline = RunHistoryParser.ParseInlineSteps(outputPayloadJson);
        return inline.Count == 0 ? activitySteps : activitySteps.Concat(inline).OrderBy(s => s.StartedAt).ToList();
    }

    /// <summary>Works out the run-level result. A Completed orchestration may still be a failed workflow, so its output decides. With no readable output it reports nothing, because claiming success would be a guess.</summary>
    private static (string? Outcome, string? Summary, string? FinalNodeId) DeriveOutcome(Application.Dtos.RunSummary run, RunTrace trace)
    {
        switch (run.Status)
        {
            case RunStatus.Cancelled:
                return DeriveCancelledOutcome(run.OutputPayloadJson);
            case RunStatus.Failed:
                // A run the Runner stopped on a failed step (build-run-failure-status) names the step and the reason in its output.
                if (run.Failure is { } failedStep)
                {
                    return ("Failed", Truncate(failedStep.Reason), failedStep.StepId);
                }

                return ("Failed", Truncate(FirstLine(trace.FailureOutput)) ?? "The run failed in the execution engine; no detail was recorded.", null);
            case RunStatus.Completed:
                if (!string.IsNullOrWhiteSpace(run.OutputPayloadJson))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(run.OutputPayloadJson);
                        var root = doc.RootElement;
                        var succeeded = root.ValueKind == JsonValueKind.Object
                            && root.TryGetProperty("Succeeded", out var s) && s.ValueKind == JsonValueKind.True;
                        var text = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("OutputSummary", out var o) && o.ValueKind == JsonValueKind.String
                            ? o.GetString() : null;
                        var final = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("FinalNodeId", out var f) && f.ValueKind == JsonValueKind.String
                            ? f.GetString() : null;
                        return (succeeded ? "Succeeded" : "Failed", Truncate(text), final);
                    }
                    catch (JsonException)
                    {
                    }
                }

                // Completed but no readable output: say only that it finished; claiming success would be a guess.
                return (null, null, null);
            default:
                return (null, null, null);
        }
    }

    /// <summary>
    /// Describes a Cancelled run. A run the Runner ended carries a reason in its output
    /// (CancellationRequested, or ApprovalRejected for a run whose rejection ended it - section 22,
    /// C3); a run cancelled while still Queued has no output at all.
    /// </summary>
    private static (string? Outcome, string? Summary, string? FinalNodeId) DeriveCancelledOutcome(string? outputPayloadJson)
    {
        if (string.IsNullOrWhiteSpace(outputPayloadJson))
        {
            return ("Cancelled", "The run was cancelled before it started.", null);
        }

        try
        {
            using var doc = JsonDocument.Parse(outputPayloadJson);
            var root = doc.RootElement;
            var reason = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("CancelReason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            var final = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("FinalNodeId", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            var summary = reason switch
            {
                "ApprovalRejected" => "An approval was rejected, so the run was ended.",
                "CancellationRequested" => "The run was cancelled on request.",
                _ => null,
            };
            return ("Cancelled", summary, final);
        }
        catch (JsonException)
        {
            return ("Cancelled", null, null);
        }
    }

    /// <summary>Keeps the first line of engine failure text, which is the message; the lines after it are a stack trace.</summary>
    private static string? FirstLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Split('\n', 2)[0].Trim();

    /// <summary>Caps text sent to Studio, because engine failure text has no length limit.</summary>
    private static string? Truncate(string? text) =>
        text is { Length: > MaxReasonLength } ? text[..MaxReasonLength] + "..." : text;
}
