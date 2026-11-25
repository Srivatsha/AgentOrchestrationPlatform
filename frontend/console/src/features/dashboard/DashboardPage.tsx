/**
 * File: DashboardPage.tsx
 * The Console's landing page, laid out as the owner-approved main-screens mockup: a white header (title, purpose,
 * project and period pickers, Start run), five key figures, then the cards Recent runs, Waiting for you,
 * Needs attention. Every number is live data from clients the Console already has (the dashboard summary,
 * the run list and the approvals list); nothing is mocked.
 *
 * What the picks cover, honestly: the project picker scopes the run figures and the two run lists; the period
 * scopes the windowed figures (run outcomes, cost) and the run lists. Approvals waiting and the queue backlog are
 * current, tenant-wide counts, and their tiles say so. No "Services" card: the Console has no service-health feed.
 *
 * Updated 2026-11-08 (build-console-design-system): PageHeader. Updated 2026-11-08 (build-user-docs): "?" help link.

 * Updated 2026-11-24 (build-console-polish part 3): mockup layout, KPI tiles, cards, period select, Start run.
 * Updated 2026-11-25 (polish final): two trend charts (runs per day by outcome, LLM cost per day) follow the project and the 7 or 30 day period; for
 * "Today" they show the last 7 days and say so in a caption (a single day has no trend to draw).
 * Updated 2026-11-25 (polish final): "Failed runs (24 h)" replaces the always-on Queue backlog tile (a link to Runs filtered to Failed and since
 * yesterday's date, because the Runs date filter has day granularity); Queue backlog shows only while queue items are waiting.
 */
import { useState, type ReactNode } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { ProjectDropdown } from '@/shared/ui/ProjectDropdown';
import { RunStatusBadge } from '@/shared/ui/StatusBadge';
import { Button, PageHeader } from '@/shared/ui';
import { IconActivity, IconApprovals, IconCheckCircle, IconPlay, IconQueues, IconSparkCost, IconX } from '@/shared/ui/icons';
import { useCanDo } from '@/features/auth/permissionMatrix';
import { StartRunDialog } from '@/features/runs/StartRunDialog';
import { formatDuration } from '@/features/studio/domain/runs/runView';
import type { RunSummary } from '@/shared/api/types';
import { useDashboardSummary } from './hooks/useDashboardSummary';
import { useDashboardLists, type ListState } from './hooks/useDashboardLists';
import { KpiTile } from './KpiTile';
import { useFailedRuns24h } from './hooks/useFailedRuns24h';
import { useDashboardDaily } from './hooks/useDashboardDaily';
import { CostPerDayChart, RunsPerDayChart } from './charts/TrendCharts';

/** The periods on offer. They map to the summary's window in days and to the run lists' start-time filter. */
const PERIOD_OPTIONS = [
  { label: 'Today', days: 1 },
  { label: 'Last 7 days', days: 7 },
  { label: 'Last 30 days', days: 30 },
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

/** A titled card with an optional link at the right of its heading. */
function DashCard({ title, link, className = '', children }: { title: string; link?: { to: string; label: string }; className?: string; children: ReactNode }) {
  return (
    <section aria-label={title} className={`min-w-0 rounded-lg border border-line bg-surface shadow-sm ${className}`}>
      <h2 className="flex items-center border-b border-line px-4 py-3 text-[15px] font-semibold text-ink">
        {title}
        {link && (
          <Link to={link.to} className="ml-auto text-sm font-semibold text-accent hover:underline">
            {link.label}
          </Link>
        )}
      </h2>
      {children}
    </section>
  );
}

/** A card's loading, failed or empty line, or null when the list has rows. */
function listNotice(state: ListState<unknown>, empty: string): ReactNode {
  if (state.isLoading) return <p className="px-4 py-3 text-sm text-ink-soft">Loading…</p>;
  if (state.failed) return <p className="px-4 py-3 text-sm text-ink-soft" role="status">Could not load this list.</p>;
  if (state.items.length === 0) return <p className="px-4 py-3 text-sm text-ink-soft">{empty}</p>;
  return null;
}

/** Run duration for the table, "—" while unfinished. */
function durationOf(run: RunSummary): string {
  return run.startedAt && run.completedAt ? formatDuration(run.completedAt.getTime() - run.startedAt.getTime()) : '—';
}

/**
 * The landing page.
 * @returns The page.
 * @remarks
 * Steps:
 * 1. Read the project scope from the URL (absent = All projects) and keep the period in state.
 * 2. Load the summary and the card lists for that project and period.
 * 3. Render the header, the five key figures (each only from data the summary serves), then the cards.
 * 4. Start run opens the Runs page's own dialog (same permission, same promoted-version rule) and opens the new run.
 */
export function DashboardPage() {
  const { projectId: selectedProjectId } = useProjectScope();
  const navigate = useNavigate();
  const canStart = useCanDo('run.start');
  const [windowDays, setWindowDays] = useState(7);
  const [showStart, setShowStart] = useState(false);
  const { summary, isLoading, error, refresh } = useDashboardSummary(windowDays, selectedProjectId);
  const [listToken, setListToken] = useState(0);
  const { recentRuns, failedRuns, pendingApprovals } = useDashboardLists(windowDays, selectedProjectId, listToken);
  const failed24h = useFailedRuns24h(selectedProjectId, listToken);
  // Daily buckets exist for 7 and 30 days; "Today" falls back to the last 7 days, with a caption saying so.
  const trendDays: 7 | 30 = windowDays === 30 ? 30 : 7;
  const daily = useDashboardDaily(trendDays, selectedProjectId, listToken);
  const trendCaption = windowDays === 1 ? 'Showing the last 7 days; a single day has no trend to draw.' : undefined;
  const periodLabel = PERIOD_OPTIONS.find((p) => p.days === windowDays)?.label.toLowerCase() ?? `${windowDays} days`;
  const projectNote = selectedProjectId ? 'Selected project' : undefined;
  const tenantNote = selectedProjectId ? 'All projects' : undefined;

  // The Runs page's date filter is a local day, so "last 24 hours" links to the day before today (a little wider, never narrower).
  const yesterday = new Date(Date.now() - 24 * 60 * 60 * 1000);
  const fromDay = `${yesterday.getFullYear()}-${String(yesterday.getMonth() + 1).padStart(2, '0')}-${String(yesterday.getDate()).padStart(2, '0')}`;
  const failedRunsHref = `/runs?status=Failed&from=${fromDay}${selectedProjectId ? `&projectId=${encodeURIComponent(selectedProjectId)}` : ''}`;
  const showQueueTile = summary !== null && summary.queues.newCount > 0;

  const attentionRows: { key: string; title: string; detail: ReactNode }[] = [];
  if (summary && summary.approvals.breachedCount > 0) {
    attentionRows.push({
      key: 'sla',
      title: `${summary.approvals.breachedCount} approval${summary.approvals.breachedCount === 1 ? '' : 's'} past the SLA deadline`,
      detail: <Link to="/approvals" className="text-accent hover:underline">Open approvals</Link>,
    });
  }
  if (summary && summary.queues.abandonedCount + summary.queues.failedCount > 0) {
    attentionRows.push({
      key: 'queue',
      title: `${summary.queues.failedCount} failed and ${summary.queues.abandonedCount} abandoned queue item${summary.queues.failedCount + summary.queues.abandonedCount === 1 ? '' : 's'}`,
      detail: <Link to="/runs?tab=queues" className="text-accent hover:underline">Open queues</Link>,
    });
  }
  for (const run of failedRuns.items) {
    attentionRows.push({
      key: run.runId,
      title: `${run.workflowName ?? 'Workflow'}${run.workflowVersionNumber !== null ? ` v${run.workflowVersionNumber}` : ''} failed`,
      detail: <Link to={`/runs/${run.runId}`} className="text-accent hover:underline">Open run</Link>,
    });
  }

  return (
    <div className="flex flex-col gap-5">
      <PageHeader
        help="dashboard"
        title="Dashboard"
        subtitle="What is running, what needs you, and how your workflows are doing."
        className="mb-0"
        actions={
          <>
            <ProjectDropdown />
            <label className="flex items-center text-sm">
              <span className="sr-only">Period</span>
              <select className="field-input py-1 text-sm" value={windowDays} onChange={(e) => setWindowDays(Number(e.target.value))}>
                {PERIOD_OPTIONS.map((opt) => (
                  <option key={opt.days} value={opt.days}>
                    {opt.label}
                  </option>
                ))}
              </select>
            </label>
            <Button
              onClick={() => {
                refresh();
                setListToken((t) => t + 1);
              }}
            >
              Refresh
            </Button>
            {canStart && (
              <Button variant="primary" onClick={() => setShowStart(true)}>
                <IconPlay size={14} />
                Start run
              </Button>
            )}
          </>
        }
      />

      {isLoading && <p className="text-sm text-ink-soft">Loading dashboard…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {summary && (
        <section aria-label="Key figures" className={`grid grid-cols-1 gap-3 sm:grid-cols-2 ${showQueueTile ? 'lg:grid-cols-6' : 'lg:grid-cols-5'}`}>
          <KpiTile
            label="Runs"
            icon={<IconActivity size={14} />}
            value={summary.runs.queued + summary.runs.running + summary.runs.paused + summary.runs.completed + summary.runs.failed + summary.runs.cancelled}
            sub={`${summary.runs.running + summary.runs.queued} running now · ${periodLabel}${projectNote ? ' · selected project' : ''}`}
          />
          <KpiTile
            label="Success rate"
            icon={<IconCheckCircle size={14} />}
            value={summary.runs.successRatePercent !== null ? `${summary.runs.successRatePercent.toFixed(0)}%` : '—'}
            sub={`${summary.runs.completed} completed · ${summary.runs.failed} failed`}
          />
          <KpiTile
            label="Waiting for you"
            icon={<IconApprovals size={14} />}
            value={summary.approvals.pendingCount}
            sub={`${summary.approvals.breachedCount > 0 ? `${summary.approvals.breachedCount} past SLA` : 'None past SLA'}${tenantNote ? ' · all projects' : ''}`}
            attention={summary.approvals.pendingCount > 0}
          />
          <KpiTile
            label="Failed runs (24 h)"
            icon={<IconX size={14} />}
            value={
              failed24h.count === null ? (
                '—'
              ) : (
                <Link to={failedRunsHref} aria-label={`Failed runs in the last 24 hours: ${failed24h.count}. Open them in Runs`} className="hover:underline focus-visible:underline">
                  {failed24h.count}
                </Link>
              )
            }
            sub={failed24h.failed ? 'Could not load' : `Last 24 hours${selectedProjectId ? ' · selected project' : ''}`}
            attention={(failed24h.count ?? 0) > 0}
          />
          {showQueueTile && (
            <KpiTile
              label="Queue backlog"
              icon={<IconQueues size={14} />}
              value={summary.queues.newCount}
              sub={`${summary.queues.inProgressCount} in progress${tenantNote ? ' · all projects' : ''}`}
            />
          )}
          <KpiTile
            label="LLM cost"
            icon={<IconSparkCost size={14} />}
            value={`$${summary.cost.totalCostUsd.toFixed(2)}`}
            sub={`${summary.cost.callCount} calls · ${periodLabel}${tenantNote ? ' · all projects' : ''}`}
          />
        </section>
      )}

      <section aria-label="Trends" className="grid grid-cols-1 gap-5 lg:grid-cols-2">
        <RunsPerDayChart days={daily.days} isLoading={daily.isLoading} failed={daily.error !== null} caption={trendCaption} />
        <CostPerDayChart days={daily.days} isLoading={daily.isLoading} failed={daily.error !== null} caption={trendCaption} />
      </section>

      <div className="grid grid-cols-1 items-start gap-5 lg:grid-cols-[minmax(0,1fr)_320px]">
        <DashCard title="Recent runs" link={{ to: '/runs', label: 'View all' }}>
          {listNotice(recentRuns, 'No runs in this period.') ?? (
            <div className="overflow-x-auto">
              <table className="data-table">
                <caption className="sr-only">Recent runs</caption>
                <thead>
                  <tr>
                    <th scope="col">Workflow</th>
                    <th scope="col">Project</th>
                    <th scope="col">Status</th>
                    <th scope="col">Started</th>
                    <th scope="col">Duration</th>
                  </tr>
                </thead>
                <tbody>
                  {recentRuns.items.map((run) => (
                    <tr key={run.runId}>
                      <td>
                        <Link to={`/runs/${run.runId}`} className="font-medium text-accent hover:underline">
                          {run.workflowName ?? 'Unnamed workflow'}
                        </Link>
                        {run.workflowVersionNumber !== null && <span className="ml-2 text-xs text-ink-soft">v{run.workflowVersionNumber}</span>}
                      </td>
                      <td className="text-ink-soft">{run.projectName ?? '—'}</td>
                      <td>
                        <RunStatusBadge status={run.status} />
                      </td>
                      <td className="text-ink-soft">{run.startedAt ? run.startedAt.toLocaleString() : '—'}</td>
                      <td className="text-ink-soft">{durationOf(run)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </DashCard>

        <DashCard title="Waiting for you" link={{ to: '/approvals', label: 'Approvals' }}>
          {listNotice(pendingApprovals, 'Nothing is waiting for a decision.') ?? (
            <ul className="grid px-4 pb-2">
              {pendingApprovals.items.map((task) => (
                <li key={task.taskId} className="grid gap-0.5 border-b border-line py-2.5 last:border-b-0">
                  <b className="text-sm font-semibold text-ink">{task.nodeName}</b>
                  <span className="text-xs text-ink-soft">
                    {task.workflowName ?? 'Workflow'} · {task.slaBreached ? 'past SLA, was due ' : 'due '}
                    {task.slaDueAt.toLocaleString()}
                  </span>
                </li>
              ))}
            </ul>
          )}
          {tenantNote && <p className="px-4 pb-3 text-xs text-ink-muted">Shows all projects.</p>}
        </DashCard>

        <DashCard title="Needs attention">
          {summary || failedRuns.failed ? (
            attentionRows.length > 0 ? (
              <ul className="grid px-4 pb-2">
                {attentionRows.map((row) => (
                  <li key={row.key} className="grid gap-0.5 border-b border-line py-2.5 last:border-b-0">
                    <b className="text-sm font-semibold text-ink">{row.title}</b>
                    <span className="text-xs text-ink-soft">{row.detail}</span>
                  </li>
                ))}
              </ul>
            ) : (
              <p className="px-4 py-3 text-sm text-ink-soft">Nothing needs attention.</p>
            )
          ) : (
            <p className="px-4 py-3 text-sm text-ink-soft">Loading…</p>
          )}
        </DashCard>
      </div>

      {showStart && (
        <StartRunDialog
          projectId={selectedProjectId}
          onClose={() => setShowStart(false)}
          onStarted={(runId) => {
            setShowStart(false);
            navigate(`/runs/${runId}`, { state: { from: '/dashboard' } });
          }}
        />
      )}
    </div>
  );
}
