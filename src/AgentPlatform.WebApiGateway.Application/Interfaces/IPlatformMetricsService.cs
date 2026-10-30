// File: IPlatformMetricsService.cs
// component-technical-specification.md §19 (Tier 4.5, build-platform-dashboard). Read-only
// cross-schema rollups for the Console's Dashboard landing page - this interface owns no table of
// its own; every implementation reads across execution.RunHistory, hitl.ApprovalTasks,
// queues.QueueItems, observability.CostLedger, and security.SessionRecordingIndex.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Read-only, tenant-scoped metric rollups for the Dashboard. Never writes anything.</summary>
public interface IPlatformMetricsService
{
    /// <remarks>
    /// Steps:
    /// 1. Scope every query to tenantId - RunHistory/CostLedger/SessionRecordingIndex all resolve
    ///    through RunHistory's own TenantId column or carry one directly; ApprovalTasks/QueueItems
    ///    resolve through their real owning parent (RunHistory, WorkQueues respectively), the same
    ///    through-the-filtered-parent pattern already proven everywhere else in this platform.
    /// 2. A window with zero matching rows in any one metric family returns a zeroed/empty result
    ///    for that family, never null or an exception - "nothing happened" is an ordinary outcome.
    /// </remarks>
    Task<DashboardSummary> GetDashboardSummaryAsync(Guid tenantId, DateTimeOffset windowStart);

    /// <summary>
    /// Added 2026-10-30 (flat project scoping): all-time metric rollups for one project - see
    /// <see cref="ProjectMetricsSummary"/>'s own header for why this is all-time rather than a
    /// rolling window, and why it reuses <see cref="RunSummary"/>/<see cref="QueueThroughputSummary"/>.
    /// </summary>
    /// <param name="tenantId">The tenant the caller is authenticated as - every query is additionally scoped by this, never by projectId alone.</param>
    /// <param name="projectId">The project to roll up metrics for.</param>
    Task<ProjectMetricsSummary> GetProjectMetricsAsync(Guid tenantId, Guid projectId);
}
