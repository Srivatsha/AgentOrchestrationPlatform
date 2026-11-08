// File: DashboardSummary.cs
// The response shapes of the Dashboard's one summary call (component-technical-specification.md
// section 19, Tier 4.5, build-platform-dashboard, revised 2026-11-07). Section 19's 2026-11-07
// amendment ratifies the single GetDashboardSummaryAsync call over the five per-family methods first
// specified. No tables are owned here. Every record documents which fields are CURRENT counts (true
// at the moment of the call) and which are WINDOWED (inside windowStart..now), because the two mix
// within a family. Also holds ProjectMetricsSummary, the all-time shape for one project.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Run counts: in-flight statuses are current, terminal statuses are windowed by the run's CompletedAt.</summary>
/// <param name="Queued">CURRENT: runs in Queued now, whatever the window.</param>
/// <param name="Running">CURRENT: runs in Running, Dispatched or Retrying now, whatever the window.</param>
/// <param name="Paused">CURRENT: runs Paused on a human-approval wait now.</param>
/// <param name="Completed">WINDOWED: Completed runs whose CompletedAt is inside the window.</param>
/// <param name="Failed">WINDOWED: Failed runs whose CompletedAt is inside the window.</param>
/// <param name="Cancelled">WINDOWED: Cancelled runs whose CompletedAt is inside the window.</param>
/// <param name="SuccessRatePercent">Completed / (Completed + Failed) * 100 over the windowed terminal counts, or null when that denominator is zero.</param>
public sealed record RunSummary(int Queued, int Running, int Paused, int Completed, int Failed, int Cancelled, double? SuccessRatePercent);

/// <summary>Approval SLA health: pending and breached counts are current, the median is windowed.</summary>
/// <param name="PendingCount">CURRENT: tasks Pending now.</param>
/// <param name="BreachedCount">CURRENT: Pending tasks whose SlaDeadline has already passed.</param>
/// <param name="MedianResolutionMinutes">WINDOWED: the true median of (ResolvedAt - CreatedAt) in fractional minutes over tasks resolved inside the window, or null when none were.</param>
public sealed record ApprovalSlaSummary(int PendingCount, int BreachedCount, double? MedianResolutionMinutes);

/// <summary>
/// Queue item throughput across the tenant's queues. For the dashboard, New, InProgress and Abandoned are
/// current and the rest is windowed. When reused by <see cref="ProjectMetricsSummary"/> there is no window:
/// Successful, Failed and the average are all-time for the project's queues.
/// </summary>
/// <param name="NewCount">CURRENT: items New now (awaiting a consumer), whatever the window.</param>
/// <param name="InProgressCount">CURRENT: items claimed and being processed now.</param>
/// <param name="SuccessfulCount">WINDOWED: items Successful whose EndedAt is inside the window (all-time in project metrics).</param>
/// <param name="FailedCount">WINDOWED: items Failed whose EndedAt is inside the window (all-time in project metrics).</param>
/// <param name="AbandonedCount">CURRENT: items Abandoned by the stale-claim sweep and waiting for a manual re-queue. Never included in New, InProgress or Failed.</param>
/// <param name="AverageProcessingSeconds">WINDOWED: mean of (EndedAt - StartedAt) in fractional seconds over Successful or Failed items completed in the window, ignoring items with no StartedAt; null when none (all-time in project metrics).</param>
public sealed record QueueThroughputSummary(int NewCount, int InProgressCount, int SuccessfulCount, int FailedCount, int AbandonedCount, double? AverageProcessingSeconds);

/// <summary>A windowed rollup of <c>observability.CostLedger</c> (written by the LLM Gateway); adds no cost-tracking logic.</summary>
/// <param name="TotalCostUsd">WINDOWED: summed CostUsd of rows recorded inside the window.</param>
/// <param name="TotalPromptTokens">WINDOWED: summed PromptTokens as a 64-bit total (a 32-bit sum would overflow).</param>
/// <param name="TotalCompletionTokens">WINDOWED: summed CompletionTokens as a 64-bit total.</param>
/// <param name="CallCount">WINDOWED: number of CostLedger rows (LLM calls) recorded inside the window.</param>
public sealed record CostSummary(decimal TotalCostUsd, long TotalPromptTokens, long TotalCompletionTokens, int CallCount);

/// <summary>
/// Recorded sessions, counted from <c>security.SessionRecordingIndex</c>. Only sessions with recording on
/// are indexed, so this is recorded sessions, not total agent activity. The type and its property keep
/// their section 19 names; the Console labels the card "Recorded sessions".
/// </summary>
/// <param name="ActiveSessionCount">CURRENT: recorded sessions with no EndedAt, including ones that started before the window.</param>
/// <param name="TotalSessionCountInWindow">WINDOWED: recorded sessions that started inside the window, active or ended.</param>
public sealed record AgentActivitySummary(int ActiveSessionCount, int TotalSessionCountInWindow);

/// <summary>
/// Every Dashboard card's data for one tenant in one call (section 19). Runs may additionally be scoped to
/// one project; approvals, queues, cost and recorded sessions are always tenant-wide.
/// </summary>
/// <param name="Runs">Run counts (optionally project-scoped).</param>
/// <param name="Approvals">Approval SLA health (tenant-wide).</param>
/// <param name="Queues">Queue throughput (tenant-wide).</param>
/// <param name="Cost">Cost and token spend (tenant-wide).</param>
/// <param name="AgentActivity">The recorded-sessions card (tenant-wide); the field name is kept from section 19.</param>
public sealed record DashboardSummary(
    RunSummary Runs,
    ApprovalSlaSummary Approvals,
    QueueThroughputSummary Queues,
    CostSummary Cost,
    AgentActivitySummary AgentActivity);

/// <summary>
/// All-time overall metrics for one project (added 2026-10-30 for the Projects page header, ratified in
/// section 19). Unlike <see cref="DashboardSummary"/> there is no window and every count is all-time.
/// Reuses <see cref="RunSummary"/> and <see cref="QueueThroughputSummary"/> rather than inventing new shapes.
/// </summary>
/// <param name="WorkflowCount">Live registry.WorkflowDefinitions rows under this project.</param>
/// <param name="Runs">All-time run-status counts for runs of this project's workflows (including deleted workflows).</param>
/// <param name="AssetCount">assets.Assets rows under this project.</param>
/// <param name="QueueItems">All-time queue-item counts across this project's queues, including Abandoned and the all-time average processing time.</param>
public sealed record ProjectMetricsSummary(int WorkflowCount, RunSummary Runs, int AssetCount, QueueThroughputSummary QueueItems);
