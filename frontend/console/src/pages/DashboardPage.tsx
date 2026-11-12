/**
 * File: DashboardPage.tsx
 * The Console's landing page -- real data from the real `GET /api/v1/dashboard/summary` endpoint
 * (component-technical-specification.md §19, Tier 4.5). Every number here is a live rollup; none
 * of it is mocked. Revised 2026-11-08: the Runs cards follow the selected project; every other card is
 * tenant-wide and says so; "Recorded sessions" counts recorded agent sessions, not live agent work.
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader and a Toolbar for the time window and Refresh.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/dashboard`).
 */
import { useState } from 'react';
import { useProjectScope } from '../projects/useProjectScope';
import { ProjectDropdown } from '../components/ProjectDropdown';
import { useDashboardSummary } from '../hooks/useDashboardSummary';
import { Button, PageHeader, Toolbar, ToolbarGroup } from '../components/ui';
import { StatTile } from '../components/StatTile';
import { IconActivity, IconApprovals, IconClock, IconQueues, IconRuns, IconSparkCost } from '../components/icons';

const WINDOW_OPTIONS = [
  { label: '24 hours', days: 1 },
  { label: '7 days', days: 7 },
  { label: '30 days', days: 30 },
  { label: '90 days', days: 90 },
];

/** Formats an average processing time in seconds as "45s", "3m 20s" or "1h 5m"; "—" when null.
 * @param seconds Average seconds, or null when no item has finished. */
export function formatProcessingTime(seconds: number | null): string {
  if (seconds === null) return '—';
  const total = Math.round(seconds);
  if (total < 60) return `${total}s`;
  if (total < 3600) return `${Math.floor(total / 60)}m ${total % 60}s`;
  return `${Math.floor(total / 3600)}h ${Math.floor((total % 3600) / 60)}m`;
}

/** The landing page. Steps: read the project scope from the URL (absent = All projects), offer the project selector, load the summary scoped to it (runs only),
 * and label the non-run cards "All projects" while a project is selected. */
export function DashboardPage() {
  const { projectId: selectedProjectId } = useProjectScope();
  const allProjects = selectedProjectId ? 'All projects' : undefined;
  const thisProject = selectedProjectId ? 'Selected project' : undefined;
  const [windowDays, setWindowDays] = useState(7);
  const { summary, isLoading, error, refresh } = useDashboardSummary(windowDays, selectedProjectId);

  return (
    <div className="flex flex-col gap-5">
      <PageHeader
        help="dashboard"
        title="Dashboard"
        subtitle="Live rollups across runs, approvals, queues, cost, and recorded sessions."
        className="mb-0"
        actions={
          <Toolbar label="Dashboard controls">
            <ToolbarGroup label="Time window">
              {WINDOW_OPTIONS.map((opt) => (
                <Button
                  key={opt.days}
                  size="sm"
                  variant={windowDays === opt.days ? 'primary' : 'ghost'}
                  aria-pressed={windowDays === opt.days}
                  onClick={() => setWindowDays(opt.days)}
                >
                  {opt.label}
                </Button>
              ))}
            </ToolbarGroup>
            <ToolbarGroup label="Project">
              <ProjectDropdown />
            </ToolbarGroup>
            <ToolbarGroup>
              <Button onClick={refresh}>Refresh</Button>
            </ToolbarGroup>
          </Toolbar>
        }
      />

      {isLoading && <p className="text-sm text-ink-soft">Loading dashboard…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {summary && (
        <>
          <section aria-label={selectedProjectId ? 'Run status (selected project)' : 'Run status'} className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <StatTile
              label="Running"
              value={summary.runs.running + summary.runs.queued}
              sub={`${summary.runs.paused} paused on approval`}
              scope={thisProject}
              icon={<IconRuns size={18} />}
            />
            <StatTile
              label="Success rate"
              value={summary.runs.successRatePercent !== null ? `${summary.runs.successRatePercent.toFixed(0)}%` : '—'}
              sub={`${summary.runs.completed} completed · ${summary.runs.failed} failed`}
              scope={thisProject}
              icon={<IconActivity size={18} />}
              tone={summary.runs.successRatePercent === null ? 'default' : summary.runs.successRatePercent >= 90 ? 'success' : 'warning'}
            />
            <StatTile
              label="Approvals pending"
              value={summary.approvals.pendingCount}
              sub={summary.approvals.breachedCount > 0 ? `${summary.approvals.breachedCount} breached SLA` : 'None breached'}
              scope={allProjects}
              icon={<IconApprovals size={18} />}
              tone={summary.approvals.breachedCount > 0 ? 'danger' : 'default'}
            />
            <StatTile
              label="Recorded sessions"
              value={summary.agentActivity.activeSessionCount}
              sub={`${summary.agentActivity.totalSessionCountInWindow} started in window`}
              scope={allProjects}
              icon={<IconActivity size={18} />}
            />
          </section>

          <section aria-label="Queue and cost" className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <StatTile
              label="Queue items (new)"
              value={summary.queues.newCount}
              sub={`${summary.queues.inProgressCount} in progress · ${summary.queues.abandonedCount} abandoned`}
              scope={allProjects}
              icon={<IconQueues size={18} />}
            />
            <StatTile
              label="Queue throughput"
              value={summary.queues.successfulCount}
              sub={`${summary.queues.failedCount} failed · avg ${formatProcessingTime(summary.queues.averageProcessingSeconds)}`}
              scope={allProjects}
              icon={<IconQueues size={18} />}
              tone={summary.queues.failedCount > 0 ? 'warning' : 'default'}
            />
            <StatTile
              label="LLM spend"
              value={`$${summary.cost.totalCostUsd.toFixed(2)}`}
              sub={`${summary.cost.callCount} calls`}
              scope={allProjects}
              icon={<IconSparkCost size={18} />}
            />
            <StatTile
              label="Median approval time"
              value={summary.approvals.medianResolutionMinutes !== null ? `${summary.approvals.medianResolutionMinutes.toFixed(0)}m` : '—'}
              sub="Time to decision"
              scope={allProjects}
              icon={<IconClock size={18} />}
            />
          </section>
        </>
      )}
    </div>
  );
}
