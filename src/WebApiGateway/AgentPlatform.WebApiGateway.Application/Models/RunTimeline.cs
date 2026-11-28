// File: RunTimeline.cs
// The read model behind Studio's live run view: the run's status plus what each node of it has
// actually done so far. Everything here is derived from facts that really exist - the Durable Task
// Framework history of the run's orchestration instance, the persisted run row, and (for a run
// waiting on a person) the hitl.ApprovalTasks row. Nothing is inferred or invented; a node the
// history has not recorded an execution for simply has no entry.

using AgentPlatform.WebApiGateway.Application.Dtos;

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Per-node execution state, as visible in the run's history.</summary>
public enum RunNodeState
{
    /// <summary>The node's activity has been scheduled/started and has not completed.</summary>
    Running,

    /// <summary>The node completed and routed on success.</summary>
    Succeeded,

    /// <summary>The node completed with a failure (the run may still continue along an OnFailure edge).</summary>
    Failed,

    /// <summary>The node asked to wait on an external event other than an approval and has not been resumed.</summary>
    Waiting,

    /// <summary>The node is an approval step paused until a person resolves it.</summary>
    WaitingOnApproval,
}

/// <summary>One execution of a node. A node revisited by a loop appears once per visit.</summary>
/// <param name="NodeId">The graph node id.</param>
/// <param name="NodeType">The node type (e.g. <c>toolkit.http</c>, <c>approval.human</c>).</param>
/// <param name="Visit">1 for the first execution of this node in the run, 2 for the second, and so on.</param>
/// <param name="State">What the node is doing / how it finished.</param>
/// <param name="StartedAt">When the node's activity was scheduled, UTC.</param>
/// <param name="CompletedAt">When it finished, UTC; null while running or waiting.</param>
/// <param name="Summary">The node's own short human-readable result summary, if it gave one.</param>
/// <param name="ErrorCategory">Why it failed (Transient, ToolFailure, ...), when it failed.</param>
/// <param name="ErrorMessage">The failure message the node reported, when it failed.</param>
public sealed record RunNodeStep(
    string NodeId,
    string NodeType,
    int Visit,
    RunNodeState State,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string? Summary,
    string? ErrorCategory,
    string? ErrorMessage);

/// <summary>The pending approval a run is paused on.</summary>
/// <param name="ApprovalTaskId">The task a person must resolve.</param>
/// <param name="NodeId">The approval node that created it.</param>
/// <param name="AssigneeRule">Who may resolve it.</param>
/// <param name="CreatedAt">When it was raised, UTC.</param>
/// <param name="SlaDeadline">When it is due, UTC.</param>
public sealed record RunApprovalWait(string ApprovalTaskId, string NodeId, string AssigneeRule, DateTime CreatedAt, DateTime SlaDeadline);

/// <summary>What the history parser extracts, before run-level status is layered on.</summary>
/// <param name="Nodes">Node executions in the order they started.</param>
/// <param name="WaitingUntilUtc">If the run is sleeping on a durable timer (a wait node), when it wakes.</param>
public sealed record ParsedRunHistory(IReadOnlyList<RunNodeStep> Nodes, DateTime? WaitingUntilUtc, bool AwaitingApproval = false, bool InRetryBackoff = false);

/// <summary>The full timeline for one run.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Status">The run's reconciled status name (Queued, Running, Completed, Failed, ...).</param>
/// <param name="IsTerminal">True once the run can no longer change (so a client can stop polling).</param>
/// <param name="Outcome">For a terminal run: <c>Succeeded</c>, <c>Failed</c> or <c>Cancelled</c>; null while in flight.</param>
/// <param name="OutcomeSummary">The run's own final summary (its output summary or failure reason).</param>
/// <param name="FinalNodeId">The last node the run executed, once it has finished.</param>
/// <param name="StartedAt">When the run started, UTC.</param>
/// <param name="CompletedAt">When it finished, UTC.</param>
/// <param name="Nodes">Per-node execution steps.</param>
/// <param name="Approval">Set while the run is paused on a person.</param>
/// <param name="WaitingUntilUtc">Set while the run is sleeping on a wait node.</param>
/// <param name="HistoryAvailable">False when the engine has no history for the run yet (still queued, or never picked up).</param>
/// <param name="Details">The run's workflow, project, trigger and input.</param>
/// <param name="Failure">For a run that ended Failed on a named step: the step and reason (already masked and redacted). Null otherwise.</param>
public sealed record RunTimeline(
    string RunId,
    string Status,
    bool IsTerminal,
    string? Outcome,
    string? OutcomeSummary,
    string? FinalNodeId,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    IReadOnlyList<RunNodeStep> Nodes,
    RunApprovalWait? Approval,
    DateTime? WaitingUntilUtc,
    bool HistoryAvailable,
    RunDetails? Details = null,
    RunFailure? Failure = null);
