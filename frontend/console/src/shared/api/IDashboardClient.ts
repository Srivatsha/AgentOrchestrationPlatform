/**
 * File: IDashboardClient.ts
 * Added 2026-10-29 (Tier 5). Read-only contract for the landing-page metric cards -- the real
 * `GET /api/v1/dashboard/summary` the Gateway now exposes (component-technical-specification.md
 * §19, Tier 4.5). One method, since the real endpoint returns every card's data in one call --
 * see `EfPlatformMetricsService.cs`'s own header for why this collapsed from §19's original
 * five-separate-methods split. Revised 2026-11-08: optional project scope, abandoned and average processing time.
 */

/** One Dashboard summary, matching `DashboardSummary` on the Gateway exactly. Current (not windowed):
 * runs queued/running/paused, approvals pending/breached, queues new/inProgress/abandoned,
 * agentActivity.activeSessionCount; everything else is windowed. `projectId` scopes ONLY `runs`.
 * `agentActivity` counts recorded agent sessions, not live agent work. */
export interface DashboardSummary {
  runs: { queued: number; running: number; paused: number; completed: number; failed: number; cancelled: number; successRatePercent: number | null };
  approvals: { pendingCount: number; breachedCount: number; medianResolutionMinutes: number | null };
  queues: { newCount: number; inProgressCount: number; successfulCount: number; failedCount: number; abandonedCount: number; averageProcessingSeconds: number | null };
  cost: { totalCostUsd: number; totalPromptTokens: number; totalCompletionTokens: number; callCount: number };
  agentActivity: { activeSessionCount: number; totalSessionCountInWindow: number };
}

/** One project's all-time metrics, matching `ProjectMetricsSummary` on the Gateway exactly. Added
 * 2026-10-30 (flat project scoping), per the user's own request to replace the Projects page's
 * selection cards with overall metrics for whichever project is selected. */
export interface ProjectMetricsSummary {
  workflowCount: number;
  runs: { queued: number; running: number; paused: number; completed: number; failed: number; cancelled: number; successRatePercent: number | null };
  assetCount: number;
  queueItems: { newCount: number; inProgressCount: number; successfulCount: number; failedCount: number; abandonedCount: number; averageProcessingSeconds: number | null };
}

/** One UTC day of the Dashboard trend charts, matching `DashboardDailyDay` on the Gateway. */
export interface DashboardDay {
  /** The UTC day, `yyyy-MM-dd`. */
  date: string;
  completed: number;
  failed: number;
  cancelled: number;
  /** LLM cost of the day in US dollars. */
  llmCostUsd: number;
}

/** The trend data: one entry per day, oldest first, zero-filled. */
export interface DashboardDaily {
  days: DashboardDay[];
}

/** Read-only contract for the Dashboard landing page. */
export interface IDashboardClient {
  /** Fetches every Dashboard card's data for the ambient tenant in one call.
   * @param windowDays How many days back the window covers.
   * @param projectId Optional; scopes only the runs family. An unknown or foreign project is a 404. */
  getSummary(windowDays: number, projectId?: string | null): Promise<DashboardSummary>;

  /** Fetches one project's all-time metrics (workflow count, run status breakdown, asset count, queue item counts). */
  getProjectMetrics(projectId: string): Promise<ProjectMetricsSummary>;

  /**
   * Fetches the daily run outcomes and LLM cost for the trend charts (`GET /api/v1/dashboard/daily`).
   * @param days The period: 7 or 30 days.
   * @param projectId Optional project scope; omit for all projects.
   * @returns One entry per UTC day, oldest first, zero-filled.
   */
  getDaily(days: 7 | 30, projectId?: string | null): Promise<DashboardDaily>;
}
