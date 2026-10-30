// File: DashboardSummary.cs
// Added 2026-10-29 (Tier 4.5, build-platform-dashboard). component-technical-specification.md §19
// originally specified five separate IPlatformMetricsService methods (one per metric family); this
// implementation combines them into one DashboardSummary returned by one GetDashboardSummaryAsync
// call instead - a deliberate simplification over the original per-metric-method split, since this
// is a single read-only aggregator with no write surface to protect via ISP, and the one real
// consumer (the Console's Dashboard landing page) always wants every card on first paint anyway.
// No new tables are owned here - every field is a live rollup of execution.RunHistory,
// hitl.ApprovalTasks, queues.QueueItems, observability.CostLedger, and security.SessionRecordingIndex.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Run-status counts and a success rate over the requested window.</summary>
/// <param name="Queued">Rows currently Queued.</param>
/// <param name="Running">Rows currently Running (includes Dispatched/Retrying - all non-terminal, non-Paused states).</param>
/// <param name="Paused">Rows currently Paused on a human-approval wait.</param>
/// <param name="Completed">Rows that reached Completed within the window.</param>
/// <param name="Failed">Rows that reached Failed within the window.</param>
/// <param name="Cancelled">Rows that reached Cancelled within the window.</param>
/// <param name="SuccessRatePercent">Completed / (Completed + Failed) as a percentage, or null if that denominator is zero.</param>
public sealed record RunSummary(int Queued, int Running, int Paused, int Completed, int Failed, int Cancelled, double? SuccessRatePercent);

/// <summary>Approval task SLA health over the requested window.</summary>
/// <param name="PendingCount">Tasks currently Pending.</param>
/// <param name="BreachedCount">Pending tasks whose SlaDeadline has already passed.</param>
/// <param name="MedianResolutionMinutes">Median (ResolvedAt - CreatedAt) in minutes over tasks resolved within the window, or null if none resolved.</param>
public sealed record ApprovalSlaSummary(int PendingCount, int BreachedCount, double? MedianResolutionMinutes);

/// <summary>Queue throughput across every queue visible to the ambient tenant.</summary>
/// <param name="NewCount">Items currently New (awaiting a consumer) across all queues.</param>
/// <param name="InProgressCount">Items currently claimed and being processed.</param>
/// <param name="SuccessfulCount">Items that completed successfully within the window.</param>
/// <param name="FailedCount">Items that exhausted their retries within the window.</param>
public sealed record QueueThroughputSummary(int NewCount, int InProgressCount, int SuccessfulCount, int FailedCount);

/// <summary>A rollup of <c>observability.CostLedger</c> - adds no new cost-tracking logic of its own.</summary>
/// <param name="TotalCostUsd">Summed CostUsd over the window.</param>
/// <param name="TotalPromptTokens">Summed PromptTokens over the window.</param>
/// <param name="TotalCompletionTokens">Summed CompletionTokens over the window.</param>
/// <param name="CallCount">Number of CostLedger rows (LLM calls) in the window.</param>
public sealed record CostSummary(decimal TotalCostUsd, long TotalPromptTokens, long TotalCompletionTokens, int CallCount);

/// <summary>Agent session activity, proxied via <c>security.SessionRecordingIndex</c> (the one
/// cross-tenant-visible record of a session having run, per that table's own pointer-only shape).</summary>
/// <param name="ActiveSessionCount">Sessions with no EndedAt yet (still running).</param>
/// <param name="TotalSessionCountInWindow">Sessions started within the window, active or ended.</param>
public sealed record AgentActivitySummary(int ActiveSessionCount, int TotalSessionCountInWindow);

/// <summary>Every Dashboard card's data for one tenant, one call. See this file's header for why
/// this replaces the five separate per-metric-family methods §19 originally specified.</summary>
public sealed record DashboardSummary(
    RunSummary Runs,
    ApprovalSlaSummary Approvals,
    QueueThroughputSummary Queues,
    CostSummary Cost,
    AgentActivitySummary AgentActivity);

/// <summary>
/// Added 2026-10-30 (flat project scoping), per the user's own request to replace the Projects
/// page's selection cards with "overall metrics - # of workflows, success vs failures, Assets,
/// queue item counts" for whichever project the top-right dropdown has selected. All-time counts
/// (unlike <see cref="DashboardSummary"/>'s rolling window), scoped to one project - reuses
/// <see cref="RunSummary"/> and <see cref="QueueThroughputSummary"/>'s existing shapes rather than
/// inventing new ones for the same two concepts.
/// </summary>
/// <param name="WorkflowCount">registry.WorkflowDefinitions rows under this project.</param>
/// <param name="Runs">All-time run-status counts for runs of this project's workflows.</param>
/// <param name="AssetCount">assets.Assets rows under this project.</param>
/// <param name="QueueItems">All-time queue-item-status counts across this project's own queues.</param>
public sealed record ProjectMetricsSummary(int WorkflowCount, RunSummary Runs, int AssetCount, QueueThroughputSummary QueueItems);
