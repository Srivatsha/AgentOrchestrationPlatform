// File: RunContracts.cs
// Wire-level request/response shapes for RunsController - mapped to/from Application/Dtos at the
// controller boundary, per the Project structure convention's Contracts/ rule: "a Domain entity
// is never serialized directly over the wire." Not even an Application Dto is serialized
// directly here either, matching build-walking-skeleton's own precedent for this exact boundary.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/runs</c>.</summary>
/// <param name="WorkflowId">The workflow to run - its currently promoted version for this API
/// instance's configured environment is what executes.</param>
/// <param name="InputPayloadJson">The run's input payload, opaque to this component.</param>
public sealed record StartRunHttpRequest(string WorkflowId, string InputPayloadJson);

/// <summary>Response body for a successful <c>POST /api/v1/runs</c> (202 Accepted).</summary>
/// <param name="RunId">The new run's identifier - poll <c>GET /api/v1/runs/{'{'}runId{'}'}</c> for status.</param>
public sealed record StartRunHttpResponse(string RunId);

/// <summary>Response body for <c>GET /api/v1/runs/{'{'}runId{'}'}</c>.</summary>
/// <param name="RunId">The run's identifier.</param>
/// <param name="Status">The run's current status, as a string matching <c>ref.RunStatusCodes</c>.</param>
/// <param name="WorkflowVersionId">The promoted version this run executes.</param>
/// <param name="StartedAt">When dispatch actually began, if it has.</param>
/// <param name="CompletedAt">When the run reached a terminal status, if it has.</param>
/// <param name="OutputPayloadJson">The run's output payload, populated only once completed, with secret asset values masked and web address query strings removed. Always null on a list row.</param>
/// <param name="OutputWithheld">True when the run has an output that was withheld (OutputPayloadJson is null) because it could not be masked safely.</param>
/// <param name="InputWithheld">True when the run has an input that was withheld (InputPayloadJson is null) because it could not be masked safely.</param>
/// <param name="FailedStepId">For a Failed run that stopped on a step: that step's node id. Null otherwise (build-run-failure-status; additive).</param>
/// <param name="FailedStepName">That step's display name.</param>
/// <param name="FailureReason">That step's own failure message, masked and redacted; null when absent or withheld.</param>
public sealed record RunSummaryHttpResponse(
    string RunId,
    string Status,
    string WorkflowVersionId,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    string? OutputPayloadJson,
    Guid? WorkflowId = null,
    string? WorkflowName = null,
    int? WorkflowVersionNumber = null,
    Guid? ProjectId = null,
    string? ProjectName = null,
    string? Trigger = null,
    Guid? RerunOfRunId = null,
    bool CancellationRequested = false,
    DateTime? CancellationRequestedAt = null,
    string? InputPayloadJson = null,
    bool WorkflowDeleted = false,
    bool OutputWithheld = false,
    bool InputWithheld = false,
    string? FailedStepId = null,
    string? FailedStepName = null,
    string? FailureReason = null,
    RunStartedByHttp? StartedBy = null,
    RunHostHttp? RanOn = null,
    RunResumedHostHttp? ResumedOn = null);

/// <summary>Who or what started a run (build-run-origin). Label is final display text.</summary>
public sealed record RunStartedByHttp(string Kind, string Label, bool IsRerun);

/// <summary>The Runner a run started on.</summary>
public sealed record RunHostHttp(string MachineName, string RunnerId, string RunAs);

/// <summary>The Runner a run continued on after a wait; present only when it differs from the Runner it started on.</summary>
public sealed record RunResumedHostHttp(string MachineName, string RunnerId, string RunAs, string After);

public sealed record CancelRunHttpRequest(string? Reason);

public sealed record CancelRunHttpResponse(string RunId, string Status, bool CancellationRequested);

/// <summary>Added 2026-10-30. Response body for <c>GET /api/v1/runs</c> -- matches the shape
/// Console's `HttpWorkflowRunReadClient.ts` has specified since Tier 3 (`RunSummaryPageHttpResponse`),
/// now backed for real.</summary>
/// <param name="Items">This page's run summaries.</param>
/// <param name="NextCursor">An opaque cursor for the next page, or null if this was the last page.</param>
public sealed record RunSummaryPageHttpResponse(IReadOnlyList<RunSummaryHttpResponse> Items, string? NextCursor);

/// <summary>One node execution in a run's timeline.</summary>
/// <param name="NodeId">Graph node id.</param>
/// <param name="NodeType">Node type, e.g. <c>approval.human</c>.</param>
/// <param name="Visit">Which execution of this node (loops revisit nodes).</param>
/// <param name="State">Running, Succeeded, Failed, Waiting or WaitingOnApproval.</param>
/// <param name="StartedAt">When it started, UTC.</param>
/// <param name="CompletedAt">When it finished, UTC.</param>
/// <param name="Summary">The node's own short result summary.</param>
/// <param name="ErrorCategory">Failure category, when failed.</param>
/// <param name="ErrorMessage">Failure message, when failed.</param>
public sealed record RunNodeStepHttpResponse(
    string NodeId,
    string NodeType,
    int Visit,
    string State,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string? Summary,
    string? ErrorCategory,
    string? ErrorMessage);

/// <summary>The approval a paused run is waiting on.</summary>
/// <param name="ApprovalTaskId">The task a person must resolve.</param>
/// <param name="NodeId">The approval node.</param>
/// <param name="AssigneeRule">Who may resolve it.</param>
/// <param name="CreatedAt">When raised, UTC.</param>
/// <param name="SlaDeadline">When due, UTC.</param>
/// <param name="SlaBreached">True when the deadline has passed (computed server-side from the server clock).</param>
public sealed record RunApprovalWaitHttpResponse(string ApprovalTaskId, string NodeId, string AssigneeRule, DateTime CreatedAt, DateTime SlaDeadline, bool SlaBreached);

/// <summary>Response body for <c>GET /api/v1/runs/{runId}/timeline</c>.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Status">Run status name.</param>
/// <param name="IsTerminal">True when the run can no longer change - stop polling.</param>
/// <param name="Outcome">Succeeded, Failed or Cancelled once finished; otherwise null.</param>
/// <param name="OutcomeSummary">Final summary or failure reason.</param>
/// <param name="FinalNodeId">Last node executed, when finished.</param>
/// <param name="StartedAt">Run start, UTC.</param>
/// <param name="CompletedAt">Run end, UTC.</param>
/// <param name="Nodes">Node executions so far.</param>
/// <param name="Approval">Set while paused on a person.</param>
/// <param name="WaitingUntilUtc">Set while sleeping on a wait node.</param>
/// <param name="HistoryAvailable">False when the engine has no history for the run yet.</param>
public sealed record RunTimelineHttpResponse(
    string RunId,
    string Status,
    bool IsTerminal,
    string? Outcome,
    string? OutcomeSummary,
    string? FinalNodeId,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    IReadOnlyList<RunNodeStepHttpResponse> Nodes,
    RunApprovalWaitHttpResponse? Approval,
    DateTime? WaitingUntilUtc,
    bool HistoryAvailable,
    Guid? WorkflowId = null,
    string? WorkflowName = null,
    int? WorkflowVersionNumber = null,
    Guid? ProjectId = null,
    string? ProjectName = null,
    string? Trigger = null,
    Guid? RerunOfRunId = null,
    bool CancellationRequested = false,
    DateTime? CancellationRequestedAt = null,
    string? InputPayloadJson = null,
    string? FailedStepId = null,
    string? FailedStepName = null,
    string? FailureReason = null);
