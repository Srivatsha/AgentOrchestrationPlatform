/**
 * File: RunTable.tsx
 * A dense, scannable table of run summaries -- an ops console's run list is a table a person
 * scans fifty rows of in one glance, not a card grid with generous whitespace (enterprise
 * data-density bar). Each row leads with what a person recognises (workflow name, version number,
 * project, trigger, status); the run's GUID is present but secondary, small and muted under the name.
 * Keyboard-navigable: each row's workflow name is a real link, reachable and activatable by
 * Tab/Enter, not a `div onClick`.
 */
import { Link } from 'react-router-dom';
import { RunStatusBadge } from '@/shared/ui/StatusBadge';
import { formatDuration, isFinalStatus } from '@/features/studio/domain/runs/runView';
import type { RunSummary } from '@/shared/api/types';

/** Formats a nullable `Date` for display, or an em dash when absent. */
function formatDate(date: Date | null): string {
  return date ? date.toLocaleString() : '—';
}

/** How long a finished run took, or an em dash while it is still going. */
function durationText(run: RunSummary): string {
  if (!run.startedAt || !run.completedAt) return '—';
  return formatDuration(run.completedAt.getTime() - run.startedAt.getTime());
}

/** Props for {@link RunTable}. */
export interface RunTableProps {
  runs: RunSummary[];
  /**
   * The URL (path + query) of the list this table is on. Passed to the detail page as router
   * state so its Back link returns to this exact list: same project tab, same filters.
   */
  backTo?: string;
  /** Hide the Project column when the list is already scoped to one project (a project's Runs tab). */
  hideProject?: boolean;
}

/**
 * Renders a table of run summaries, one row per run, each linking to its detail page.
 * @param props See {@link RunTableProps}.
 * @returns The table, or a plain "No runs" message when `runs` is empty.
 */
export function RunTable({ runs, backTo, hideProject = false }: RunTableProps) {
  if (runs.length === 0) {
    return <p className="text-ink-soft text-sm p-4">No runs to show.</p>;
  }

  return (
    <table className="data-table">
      <caption className="sr-only">Workflow runs</caption>
      <thead>
        <tr>
          <th scope="col">Workflow</th>
          {!hideProject && <th scope="col">Project</th>}
          <th scope="col">Trigger</th>
          <th scope="col">Status</th>
          <th scope="col">Started by</th>
          <th scope="col">Started</th>
          <th scope="col">Duration</th>
        </tr>
      </thead>
      <tbody>
        {runs.map((run) => (
          <tr key={run.runId} data-testid={`run-row-${run.runId}`}>
            <td>
              <div className="flex flex-col">
                <span className="flex items-baseline gap-2">
                  <Link
                    to={`/runs/${run.runId}`}
                    state={backTo ? { from: backTo } : undefined}
                    className="font-medium text-accent hover:underline focus-visible:underline"
                  >
                    {run.workflowName ?? (run.workflowDeleted ? 'Deleted workflow' : 'Unnamed workflow')}
                  </Link>
                  {run.workflowVersionNumber !== null && (
                    <span className="text-xs text-ink-soft">v{run.workflowVersionNumber}</span>
                  )}
                </span>
                <span className="font-mono text-[11px] text-ink-muted" title={run.runId}>
                  {run.runId}
                </span>
              </div>
            </td>
            {!hideProject && <td className="text-ink-soft" data-testid="run-project">{run.projectName ?? '—'}</td>}
            <td className="text-ink-soft">{run.trigger ?? '—'}</td>
            <td>
              <div className="flex flex-col items-start gap-0.5">
                <RunStatusBadge status={run.status} />
                {run.cancellationRequested && !isFinalStatus(run.status) && (
                  <span className="text-[11px] text-warning">Cancellation requested</span>
                )}
              </div>
            </td>
            <td className="text-ink-soft" data-testid="run-started-by">{run.startedBy?.label ?? '—'}</td>
            <td className="text-ink-soft">{formatDate(run.startedAt)}</td>
            <td className="text-ink-soft">{durationText(run)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
