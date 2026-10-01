/**
 * File: RunTable.tsx
 * A dense, scannable table of run summaries -- an ops console's run list is a table a person
 * scans fifty rows of in one glance, not a card grid with generous whitespace (enterprise
 * data-density bar). Keyboard-navigable: each row is a real link, reachable and activatable by
 * Tab/Enter, not a `div onClick`.
 */
import { Link } from 'react-router-dom';
import { RunStatusBadge } from './StatusBadge';
import type { RunSummary } from '../api/types';

/** Formats a nullable `Date` for display, or an em dash when absent. */
function formatDate(date: Date | null): string {
  return date ? date.toLocaleString() : '—';
}

/** Renders a table of run summaries, one row per run, each linking to its detail page. */
export function RunTable({ runs }: { runs: RunSummary[] }) {
  if (runs.length === 0) {
    return <p className="text-ink-soft text-sm p-4">No runs to show.</p>;
  }

  return (
    <table className="data-table">
      <caption className="sr-only">Workflow runs for the current tenant</caption>
      <thead>
        <tr>
          <th scope="col">Run</th>
          <th scope="col">Status</th>
          <th scope="col">Workflow version</th>
          <th scope="col">Started</th>
          <th scope="col">Completed</th>
        </tr>
      </thead>
      <tbody>
        {runs.map((run) => (
          <tr key={run.runId}>
            <td>
              <Link
                to={`/runs/${run.runId}`}
                className="font-mono text-xs text-accent hover:underline focus-visible:underline"
              >
                {run.runId}
              </Link>
            </td>
            <td>
              <RunStatusBadge status={run.status} />
            </td>
            <td className="font-mono text-xs text-ink-soft">{run.workflowVersionId}</td>
            <td className="text-ink-soft">{formatDate(run.startedAt)}</td>
            <td className="text-ink-soft">{formatDate(run.completedAt)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
