/**
 * File: IDashboardClient.ts
 * Added 2026-10-29 (Tier 5). Read-only contract for the landing-page metric cards -- the real
 * `GET /api/v1/dashboard/summary` the Gateway now exposes (component-technical-specification.md
 * §19, Tier 4.5). One method, since the real endpoint returns every card's data in one call --
 * see `EfPlatformMetricsService.cs`'s own header for why this collapsed from §19's original
 * five-separate-methods split.
 */

/** One Dashboard summary, matching `DashboardSummary` on the Gateway exactly. */
export interface DashboardSummary {
  runs: { queued: number; running: number; paused: number; completed: number; failed: number; cancelled: number; successRatePercent: number | null };
  approvals: { pendingCount: number; breachedCount: number; medianResolutionMinutes: number | null };
  queues: { newCount: number; inProgressCount: number; successfulCount: number; failedCount: number };
  cost: { totalCostUsd: number; totalPromptTokens: number; totalCompletionTokens: number; callCount: number };
  agentActivity: { activeSessionCount: number; totalSessionCountInWindow: number };
}

/** Read-only contract for the Dashboard landing page. */
export interface IDashboardClient {
  /** Fetches every Dashboard card's data for the ambient tenant in one call.
   * @param windowDays How many days back the window covers. */
  getSummary(windowDays: number): Promise<DashboardSummary>;
}
