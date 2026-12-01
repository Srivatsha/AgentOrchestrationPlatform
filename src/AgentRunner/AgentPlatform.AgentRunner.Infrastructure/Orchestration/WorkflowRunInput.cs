// File: WorkflowRunInput.cs
// GATEWAY DISPATCH CONTRACT (constraint (c) from this chunk's pre-start review, verified against
// the real, committed source): build-web-api-gateway schedules orchestration instances with
// AgentPlatform.WebApiGateway.Infrastructure.ExternalServices.WorkflowRunOrchestrationInput
// (Guid WorkflowVersionId, string InputPayloadJson) - see that file's own header for the full
// by-name integration-contract rationale. This type is deliberately shaped identically
// (same property names, same order, same types) so DTF's JSON-based activity/orchestration input
// serialization deserializes the Gateway's actual wire payload correctly, WITHOUT this component
// taking a ProjectReference on AgentPlatform.WebApiGateway.Infrastructure. This only holds because
// the Gateway's TaskHubClient writes no "$type" (see its AddWebApiGatewayCore registration); the
// test client DtfTestClient dispatches the same way to keep that honest. The same "duplicate
// the wire shape at a cross-deployable boundary, document the source of truth" pattern
// AgentPlatform.AgentRuntime.Infrastructure.ExternalServices.HttpCredentialBrokerClient's own
// header already established for the identical situation (Runtime vs. the Credential Broker Api).
// The skeleton's own WorkflowRunInput(string WorkflowId, string InputPayloadJson) is NOT
// compatible (WorkflowId string vs WorkflowVersionId Guid) - this type replaces that shape for
// the real build, it does not extend it.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>The input recorded for one <see cref="WorkflowOrchestration"/> instance - must match build-web-api-gateway's <c>WorkflowRunOrchestrationInput</c> shape field-for-field.</summary>
/// <param name="WorkflowVersionId">The promoted version this run should fetch fresh from the Workflow Registry and execute.</param>
/// <param name="InputPayloadJson">The run's input payload, opaque to this component.</param>
/// <param name="Depth">
/// Sub-workflow nesting depth: 0 for a run the Gateway dispatched, parent depth + 1 for a run a
/// <c>workflow.call</c> node started. OPTIONAL and last so the Gateway's two-field payload still
/// deserializes (a missing value is 0) - the contract above is unchanged for the Gateway.
/// </param>
/// <param name="ParentRunId">
/// For a sub-workflow run, the Gateway-created top-level run's id. The child orchestration's
/// DTF instance id is a generated one, but its nodes keep acting under the PARENT's RunId because
/// credential checkout and approval tasks are keyed to a real execution.RunHistory row, and only
/// the top-level run has one. Null for a Gateway-dispatched run (its own instance id is the RunId).
/// </param>
/// <param name="RunStatusAware">
/// True for a run started by a build that records final status itself: the orchestration then ends with a
/// RecordRunEndActivity command. False (the default, and what an in-flight run from before this build carries)
/// issues no such command, so its recorded history still replays. See RecordRunEndActivity.
/// </param>
/// <param name="TraceParent">
/// The W3C traceparent captured by the Platform API when it started the run (build-opentelemetry), so every span
/// the Runner emits for this run joins the request's trace: one run is one trace. OPTIONAL and last: a run started
/// before this build carries none (deserializes as null) and its spans simply start a new trace. Orchestrator
/// code never reads Activity.Current; it only copies this string into activity inputs.
/// </param>
/// <param name="TraceState">The matching W3C tracestate, if any (null when absent).</param>
/// <param name="FailureStopsRun">
/// True for a run started by a build that stops a run on an unhandled step failure and records it Failed with the failed step and
/// reason (build-run-failure-status). False (the default, and what an in-flight run from before this build carries) keeps the old
/// walk exactly: a failed step followed by an Always edge carries on, and a run that ends on a failed node is Completed. Inherited
/// by sub-workflow children. OPTIONAL and last so every older payload still deserializes.
/// </param>
/// <param name="FailureEdgeExclusive">
/// True for a run started by a build where a genuinely failed step that has an OnFailure edge follows ONLY that edge, even when an
/// Always edge is declared before it (fix/always-onerror). False (the default, and what a run in flight from before this build
/// carries) keeps "first eligible edge in declaration order", so an Always edge declared first still wins and history replays
/// identically. Only meaningful together with FailureStopsRun. Inherited by sub-workflow children. OPTIONAL and last.
/// </param>
/// <param name="RecordsRunHost">
/// True for a run started by a build that records where the run executes (build-run-origin): the orchestration then schedules a RecordRunHostActivity
/// at run start and after each wait resumes. False (the default, and what a run in flight from before this build carries) schedules none, so its recorded
/// history still replays. Only top-level runs record. OPTIONAL and last.
/// </param>
public sealed record WorkflowRunInput(Guid WorkflowVersionId, string InputPayloadJson, int Depth = 0, Guid? ParentRunId = null, bool CancellationAware = false, bool RunStatusAware = false, string? TraceParent = null, string? TraceState = null, bool FailureStopsRun = false, bool FailureEdgeExclusive = false, bool RecordsRunHost = false);
