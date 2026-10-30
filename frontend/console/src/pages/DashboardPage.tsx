/**
 * File: DashboardPage.tsx
 * The Console's landing page -- real data from the real `GET /api/v1/dashboard/summary` endpoint
 * (component-technical-specification.md §19, Tier 4.5). Every number here is a live rollup; none
 * of it is mocked.
 */
import { useState } from 'react';
import { useDashboardSummary } from '../hooks/useDashboardSummary';
import { StatTile } from '../components/StatTile';
import { IconActivity, IconApprovals, IconClock, IconQueues, IconRuns, IconSparkCost } from '../components/icons';

const WINDOW_OPTIONS = [
  { label: '24 hours', days: 1 },
  { label: '7 days', days: 7 },
  { label: '30 days', days: 30 },
  { label: '90 days', days: 90 },
];

export function DashboardPage() {
  const [windowDays, setWindowDays] = useState(7);
  const { summary, isLoading, error, refresh } = useDashboardSummary(windowDays);

  return (
    <div className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="font-display text-xl font-semibold text-ink">Dashboard</h1>
          <p className="text-sm text-ink-soft">Live rollups across runs, approvals, queues, cost, and agent activity.</p>
        </div>
        <div className="flex items-center gap-2">
          <div className="flex rounded-md border border-border bg-surface p-0.5">
            {WINDOW_OPTIONS.map((opt) => (
              <button
                key={opt.days}
                type="button"
                onClick={() => setWindowDays(opt.days)}
                className={`rounded-sm px-2.5 py-1 text-xs font-medium transition-colors ${
                  windowDays === opt.days ? 'bg-accent text-accent-ink' : 'text-ink-soft hover:bg-surface-2'
                }`}
              >
                {opt.label}
              </button>
            ))}
          </div>
          <button type="button" onClick={refresh} className="btn-secondary">
            Refresh
          </button>
        </div>
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading dashboard…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {summary && (
        <>
          <section aria-label="Run status" className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <StatTile
              label="Running"
              value={summary.runs.running + summary.runs.queued}
              sub={`${summary.runs.paused} paused on approval`}
              icon={<IconRuns size={18} />}
            />
            <StatTile
              label="Success rate"
              value={summary.runs.successRatePercent !== null ? `${summary.runs.successRatePercent.toFixed(0)}%` : '—'}
              sub={`${summary.runs.completed} completed · ${summary.runs.failed} failed`}
              icon={<IconActivity size={18} />}
              tone={summary.runs.successRatePercent === null ? 'default' : summary.runs.successRatePercent >= 90 ? 'success' : 'warning'}
            />
            <StatTile
              label="Approvals pending"
              value={summary.approvals.pendingCount}
              sub={summary.approvals.breachedCount > 0 ? `${summary.approvals.breachedCount} breached SLA` : 'None breached'}
              icon={<IconApprovals size={18} />}
              tone={summary.approvals.breachedCount > 0 ? 'danger' : 'default'}
            />
            <StatTile
              label="Agent sessions"
              value={summary.agentActivity.activeSessionCount}
              sub={`${summary.agentActivity.totalSessionCountInWindow} in window`}
              icon={<IconActivity size={18} />}
            />
          </section>

          <section aria-label="Queue and cost" className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <StatTile
              label="Queue items (new)"
              value={summary.queues.newCount}
              sub={`${summary.queues.inProgressCount} in progress`}
              icon={<IconQueues size={18} />}
            />
            <StatTile
              label="Queue throughput"
              value={summary.queues.successfulCount}
              sub={`${summary.queues.failedCount} failed`}
              icon={<IconQueues size={18} />}
              tone={summary.queues.failedCount > 0 ? 'warning' : 'default'}
            />
            <StatTile
              label="LLM spend"
              value={`$${summary.cost.totalCostUsd.toFixed(2)}`}
              sub={`${summary.cost.callCount} calls`}
              icon={<IconSparkCost size={18} />}
            />
            <StatTile
              label="Median approval time"
              value={summary.approvals.medianResolutionMinutes !== null ? `${summary.approvals.medianResolutionMinutes.toFixed(0)}m` : '—'}
              sub="Time to decision"
              icon={<IconClock size={18} />}
            />
          </section>
        </>
      )}
    </div>
  );
}
