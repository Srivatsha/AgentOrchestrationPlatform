// File: WorkflowRunOutput.cs
// The typed result Durable Task Framework records as the orchestration's final output on
// completion, surfaced later via OrchestrationState.Output - exactly what
// build-web-api-gateway's own DurableTaskWorkflowRunDispatcher.GetStatusAsync reads back as
// OutputPayloadJson for a Completed run. Kept Infrastructure-local, like WorkflowRunInput, since
// it exists only to satisfy TaskOrchestration<TResult,TInput>'s generic parameter.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>The final result recorded for one completed <see cref="WorkflowOrchestration"/> instance.</summary>
/// <param name="FinalNodeId">The last node the interpreter executed before the walk completed.</param>
/// <param name="Succeeded">Whether the run finished on a terminal node reached via success routing, rather than an unrecovered failure.</param>
/// <param name="OutputSummary">A short, human-readable summary of the run's final node output.</param>
/// <param name="OutputPayloadJson">The final node's structured output as JSON, if any.</param>
/// <param name="InlineSteps">
/// Steps that ran without an activity, so they left no record in engine history: orchestration-level
/// nodes, and a node that failed before its activity was scheduled (an unresolved binding, say). The
/// output is the only place their result and failure reason can be seen. Optional and last so an
/// output recorded before this field existed still deserializes.
/// </param>
/// <param name="Cancelled">True when the run ended Cancelled (a cancel request, or a rejected approval).</param>
/// <param name="CancelReason">Why it was cancelled (see RunEndClassifier).</param>
/// <param name="FailedNodeId">
/// Set only for a run started with FailureStopsRun that ended Failed (build-run-failure-status): the step at which the walk
/// stopped. A terminal node an author configured to end Failed never sets it: that is a business outcome and the run stays Completed with Succeeded=false (owner decision 2026-11-28). Null for every other output, including every output
/// recorded before this field existed. A non-null value is what makes a normally returned output read as a Failed run.
/// </param>
/// <param name="FailedNodeName">The failed step's display name (its id when it has none). Set together with FailedNodeId.</param>
/// <param name="FailureReason">The failed step's own message, first line only and capped; never a stack trace. Set together with FailedNodeId.</param>
/// <param name="FailureCategory">The failed step's error category (Transient, ToolFailure, Validation and so on); null when the walk stopped on something with no category.</param>
public sealed record WorkflowRunOutput(string FinalNodeId, bool Succeeded, string? OutputSummary, string? OutputPayloadJson, IReadOnlyList<InlineNodeStep>? InlineSteps = null, bool Cancelled = false, string? CancelReason = null, string? FailedNodeId = null, string? FailedNodeName = null, string? FailureReason = null, string? FailureCategory = null);

/// <summary>One node execution that left no activity record in engine history.</summary>
/// <param name="NodeId">The node that ran.</param>
/// <param name="NodeType">The node's type.</param>
/// <param name="Visit">Which visit to this node within the run.</param>
/// <param name="Succeeded">Whether the node routed on success.</param>
/// <param name="StartedAt">Orchestration time when the step began.</param>
/// <param name="CompletedAt">Orchestration time when the step ended.</param>
/// <param name="Summary">The step's summary, if any. Carries counts, never resolved values.</param>
/// <param name="ErrorCategory">Why the step failed, by category, when it did.</param>
/// <param name="ErrorMessage">The failure text, which names a property and reference but no resolved value.</param>
public sealed record InlineNodeStep(string NodeId, string NodeType, int Visit, bool Succeeded, DateTime StartedAt, DateTime CompletedAt, string? Summary, string? ErrorCategory, string? ErrorMessage);
