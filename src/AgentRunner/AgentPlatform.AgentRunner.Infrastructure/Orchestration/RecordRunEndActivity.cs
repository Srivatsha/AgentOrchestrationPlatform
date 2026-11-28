// File: RecordRunEndActivity.cs
// The DTF activity a top-level run schedules as its very last command, to write its final status
// into execution.RunHistory. The write is an activity rather than orchestrator code because it is
// real I/O, which §7 forbids in the orchestrator body; the recorded activity result, not the
// write, is what replay sees.
//
// REPLAY SAFETY: the command is appended after every command a run already issued, and only for a
// run whose input says RunStatusAware (WorkflowRunInput), which the Gateway sets on runs it starts
// from this build on. A run in flight when this deployed carries no such flag, issues exactly the
// commands it always did, and so replays without a NonDeterministicOrchestrationException; its
// final status is still caught by the Gateway's read path and by the repair tool.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;

using DurableTask.Core;

using Microsoft.Extensions.Logging;

/// <summary>Input to <see cref="RecordRunEndActivity"/>.</summary>
/// <param name="InstanceId">The orchestration instance id, which is the RunId of a top-level run.</param>
/// <param name="Status">The final status to record: Completed, Failed or Cancelled.</param>
/// <param name="Output">The run's output, or <see langword="null"/> when the run faulted before producing one.</param>
/// <summary>
/// The end-of-run command. TraceParent/TraceState/RunStartedUtc (build-opentelemetry) are optional and last so a
/// record from a history written before this build still deserializes; they let the activity complete the run span.
/// </summary>
public sealed record RunEndRecord(string InstanceId, RecordedRunStatus Status, WorkflowRunOutput? Output, string? TraceParent = null, string? TraceState = null, DateTime? RunStartedUtc = null);

/// <summary>Writes a finished run's final status through <see cref="IRunStatusRecorder"/>.</summary>
public sealed class RecordRunEndActivity : AsyncTaskActivity<RunEndRecord, bool>
{
    /// <summary>The category recorded when a run ended Failed on a step that carries no error category. A terminal node ending Failed is a business outcome and records Completed, not this.</summary>
    public const string BusinessLogicFailureCategory = "BusinessLogicFailure";

    private readonly IRunStatusRecorder _recorder;
    private readonly ILogger<RecordRunEndActivity> _logger;
    private readonly RunSpanTracker _tracker;
    private readonly AgentPlatform.BrowserEngine.Application.Execution.IBrowserRunLifecycle? _browser;

    /// <summary>Creates the activity.</summary>
    /// <param name="recorder">The status writer.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="tracker">The run span tracker; the shared instance when null.</param>
    /// <param name="browser">Closes the run's browser sessions at run end (build-browser-engine, BE-C42); null when the host composes no Browser engine.</param>
    public RecordRunEndActivity(IRunStatusRecorder recorder, ILogger<RecordRunEndActivity> logger, RunSpanTracker? tracker = null, AgentPlatform.BrowserEngine.Application.Execution.IBrowserRunLifecycle? browser = null)
    {
        _browser = browser;
        _recorder = recorder;
        _logger = logger;
        _tracker = tracker ?? RunSpanTracker.Shared;
    }

    /// <summary>Closes every browser session of the run (Completed, Failed or Cancelled; BE-C42). It never throws and never changes the run's result.</summary>
    /// <param name="record">The run end record; the instance id of a top-level run is its run id.</param>
    private async Task CloseBrowserSessionsAsync(RunEndRecord record)
    {
        if (_browser is null || !Guid.TryParse(record.InstanceId, out var runId))
        {
            return;
        }

        try
        {
            var reason = record.Status switch { RecordedRunStatus.Cancelled => "cancel", RecordedRunStatus.Failed => "failure", _ => "runEnd" };
            await _browser.CloseRunAsync(runId, reason).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Closing the browser sessions of run {InstanceId} raised {FailureType}.", record.InstanceId, ex.GetType().Name);
        }
    }

    /// <summary>Records the final status.</summary>
    /// <param name="context">The DTF task context.</param>
    /// <param name="record">What to record.</param>
    /// <returns>Whether a row changed (false when it was already final or has no row).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Serialize the output (if any) to the JSON stored in execution.RunOutputs.
    /// 2. Ask the recorder to write the status (for a run that stopped on a failed step, with the failure's category and
    ///    message as well); its SQL guard refuses to touch a row that is already final.
    /// 3. A failed write is logged and swallowed: throwing would fail the activity, and an activity
    ///    failure inside the orchestration would turn a good run into a failed one. The row is then
    ///    left for the Gateway's read-time reconcile or the repair tool.
    /// </remarks>
    protected override async Task<bool> ExecuteAsync(TaskContext context, RunEndRecord record)
    {
        // Telemetry: complete the run span and record run metrics first; the tracker never throws.
        _tracker.CompleteRun(record);
        await CloseBrowserSessionsAsync(record).ConfigureAwait(false);
        try
        {
            var outputJson = record.Output is null ? null : JsonSerializer.Serialize(record.Output);
            // A run that ended Failed on a named step also fills RunOutputs.ErrorCategory / ErrorDetail (the step's own message).
            var failed = record.Status == RecordedRunStatus.Failed && record.Output?.FailedNodeId is not null;
            var changed = failed
                ? await _recorder.RecordFinalAsync(record.InstanceId, record.Status, outputJson, record.Output!.FailureCategory ?? BusinessLogicFailureCategory, record.Output.FailureReason, CancellationToken.None).ConfigureAwait(false)
                : await _recorder.RecordAsync(record.InstanceId, record.Status, outputJson, CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation("Recorded final status {Status} for run {InstanceId} (row changed: {Changed}).", record.Status, record.InstanceId, changed);
            return changed;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record final status {Status} for run {InstanceId}; it will be reconciled on read or by the repair tool.", record.Status, record.InstanceId);
            return false;
        }
    }
}
