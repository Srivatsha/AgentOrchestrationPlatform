// File: IPlatformMetricsService.cs
// component-technical-specification.md section 19 (Tier 4.5, build-platform-dashboard, revised
// 2026-11-07). The read-only, tenant-scoped rollup contract behind the Console's Dashboard landing
// page. It owns no table; its implementation reads across execution.RunHistory, hitl.ApprovalTasks,
// queues.QueueItems, observability.CostLedger and security.SessionRecordingIndex. Section 19 records
// the 2026-11-07 amendments this contract follows: one summary call instead of five per-family
// methods, an optional project scope on the run family only, and a recorded DIP exception that lets
// the implementation issue read-only cross-schema SQL.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Read-only, tenant-scoped metric rollups for the Dashboard. Never writes anything.</summary>
public interface IPlatformMetricsService
{
    /// <summary>
    /// Returns every dashboard card's data for one tenant in one call (section 19, SRP amendment).
    /// </summary>
    /// <remarks>
    /// Steps (section 19):
    /// 1. Scope every query to tenantId. Tables with no tenant column of their own (ApprovalTasks,
    ///    QueueItems, SessionRecordingIndex) resolve it through their owning parent (RunHistory, WorkQueues).
    /// 2. When projectId is supplied, additionally scope the RUN family through
    ///    WorkflowDefinitions.ProjectId. The caller validates the project through IProjectReader first.
    ///    Approvals, queues, cost and recorded sessions stay tenant-wide.
    /// 3. Runs: Queued, Running (Running + Dispatched + Retrying) and Paused are current counts, whatever
    ///    the window. Completed, Failed and Cancelled count rows whose CompletedAt (the run's end time)
    ///    falls in the window. Success rate = Completed / (Completed + Failed), null when zero.
    /// 4. Approvals: Pending and breached counts are current. The median resolution time is a true
    ///    median (not an average) over tasks resolved in the window, in fractional minutes, null when none.
    /// 5. Queues: New, InProgress and Abandoned are current; Successful and Failed count items whose
    ///    EndedAt is in the window; average processing time (EndedAt - StartedAt, in seconds) is over
    ///    items completed in the window, null when none.
    /// 6. Cost: sums observability.CostLedger rows in the window; token sums are 64-bit.
    /// 7. Recorded sessions: active (no EndedAt, current) and started in the window.
    /// 8. A family with no rows returns zeroes (null for rates, medians and averages), never an exception.
    /// </remarks>
    /// <param name="tenantId">The tenant the caller is authenticated as; taken from validated claims, never from a request.</param>
    /// <param name="projectId">Optional project to scope the run family to; null for the whole tenant.</param>
    /// <param name="windowStart">Start of the window (the window runs from here to now).</param>
    /// <returns>Every card's data.</returns>
    Task<DashboardSummary> GetDashboardSummaryAsync(Guid tenantId, Guid? projectId, DateTimeOffset windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds = null);

    /// <summary>
    /// Daily buckets of run outcomes and LLM cost for the Dashboard charts: one entry per UTC day for the last
    /// <paramref name="days"/> days including today, oldest first, zero-filled.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Scope to tenantId (from claims), the optional validated projectId and the caller's accessible projects,
    ///    exactly as the summary does.
    /// 2. Group terminal runs by the UTC day of CompletedAt and CostLedger by the day of RecordedAt.
    /// 3. Fill every day of the window, including days with no rows.
    /// </remarks>
    /// <param name="tenantId">The caller's tenant from validated claims.</param>
    /// <param name="days">Number of days (7 or 30), validated by the caller.</param>
    /// <param name="projectId">Optional project, already validated by the caller.</param>
    /// <param name="accessibleProjectIds">The caller's reachable project ids, or null when unrestricted.</param>
    /// <returns>The buckets.</returns>
    Task<DashboardDaily> GetDailyBucketsAsync(Guid tenantId, int days, Guid? projectId, IReadOnlyCollection<Guid>? accessibleProjectIds = null);

    /// <summary>
    /// All-time metric rollups for one project (ratified in section 19; added 2026-10-30 for the Projects
    /// page's header). Carries no approvals, cost or recorded sessions and is not a replacement for the
    /// project-scoped summary above.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Count the project's workflows, all-time run statuses, assets and queue items by status.
    /// 2. Scope every query by tenantId as well as projectId, never by projectId alone.
    /// 3. The caller validates projectId through IProjectReader first (404 for a missing or foreign id).
    /// </remarks>
    /// <param name="tenantId">The tenant the caller is authenticated as - every query is additionally scoped by this, never by projectId alone.</param>
    /// <param name="projectId">The project to roll up metrics for.</param>
    /// <returns>The project's all-time rollup.</returns>
    Task<ProjectMetricsSummary> GetProjectMetricsAsync(Guid tenantId, Guid projectId);
}
