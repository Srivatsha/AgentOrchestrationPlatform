// File: WorkflowRunOrchestrationInput.cs
// The exact input shape passed to the Durable Task Framework orchestration instance this
// component schedules by name (see Application/Interfaces/IWorkflowRunDispatcher.cs's file
// header for the full by-name integration contract). Kept as its own file, not inlined into the
// dispatcher class, because it is effectively a wire contract with build-agent-runner-executor's
// future orchestrator - whatever DTF-serializes this record's shape must be exactly what that
// component's IWorkflowOrchestrator.RunAsync(OrchestrationContext, WorkflowRunInput) deserializes.
// Carries only a version pointer and the input payload, never the full graph - the same
// component-technical-specification.md §3 rationale for the (superseded, per this chunk's own
// chat decision) message-bus design: "Runners fetch that from the Registry to avoid stale copies
// in the queue."

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>
/// The orchestration input this component schedules a Durable Task Framework instance with.
/// </summary>
/// <param name="WorkflowVersionId">The promoted version a future Runner should fetch and execute.</param>
/// <param name="InputPayloadJson">The run's input payload, opaque to this component.</param>
/// <param name="CancellationAware">Always true for a run this build starts. It tells the Runner this run may use
/// the cancel-propagation features that change its recorded history (an explicit sub-workflow instance id), which
/// a run started before cancellation existed must not use or it would no longer replay. Absent in older inputs,
/// where it deserializes as false.</param>
/// <param name="RunStatusAware">Always true for a run this build starts. It tells the Runner to record this run's final
/// status itself, which appends one command to its history; a run started before the Runner could do that must not get
/// the command or it would no longer replay. Absent in older inputs, where it deserializes as false.</param>
/// <param name="TraceParent">The W3C traceparent of the run-start span (build-opentelemetry), carried so the Runner's spans join the same trace. Absent in older inputs (null). The Runner's WorkflowRunInput has the same trailing properties, but its Depth/ParentRunId sit before them: DTF serializes by name, so order does not matter.</param>
/// <param name="TraceState">The matching W3C tracestate, or null.</param>
/// <param name="FailureStopsRun">Always true for a run this build starts (build-run-failure-status). It tells the Runner to stop the run on an unhandled step failure and record it Failed with the failed step and reason. A run in flight from before this field existed lacks it and keeps the old behaviour.</param>
/// <param name="RecordsRunHost">Set true by the dispatcher for a run this build starts (build-run-origin). It tells the Runner to record where the run executes, at start and after each wait. Default false: a payload without it (a run in flight from before) records nothing and replays unchanged.</param>
/// <param name="FailureEdgeExclusive">Always true for a run this build starts (fix/always-onerror). It tells the Runner that a failed step with an OnFailure edge follows only that edge, never an Always edge declared before it. A run in flight from before this field existed lacks it and keeps first-declared-edge routing.</param>
public sealed record WorkflowRunOrchestrationInput(Guid WorkflowVersionId, string InputPayloadJson, bool CancellationAware = true, bool RunStatusAware = true, string? TraceParent = null, string? TraceState = null, bool FailureStopsRun = true, bool FailureEdgeExclusive = true, bool RecordsRunHost = false);
