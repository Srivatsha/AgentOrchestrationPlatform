/**
 * File: RunListPage.tsx
 * Corrected 2026-10-30: `GET /api/v1/runs` is now real (RunsController.ListRuns, backed by
 * IWorkflowRunReader.ListAsync over execution.RunHistory) -- no longer MSW-mocked. Every row this
 * page renders is a real run; clicking one opens the real, server-backed run-detail page.
 */
import { RunTable } from '../components/RunTable';
import { useWorkflowRuns } from '../hooks/useWorkflowRuns';

/**
 * Renders the run list page: a refreshable table of run summaries plus loading/error states.
 * @returns The page element. Guarantees the caller (the router) a self-contained view that never
 * needs run data passed in -- all fetching and refresh state live in `useWorkflowRuns`.
 */
export function RunListPage() {
  const { runs, isLoading, error, refresh } = useWorkflowRuns();

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <h1 className="text-xl font-display font-semibold text-ink">Runs</h1>
        <button
          type="button"
          onClick={refresh}
          className="rounded-sm border border-border px-3 py-1.5 text-sm text-ink-soft hover:bg-surface-2"
        >
          Refresh
        </button>
      </div>

      {isLoading && <p className="text-ink-soft text-sm">Loading runs…</p>}
      {error && (
        <p className="text-danger text-sm" role="alert">
          {error.message}
        </p>
      )}
      {!isLoading && !error && (
        <div className="rounded-md border border-line bg-surface overflow-hidden">
          <RunTable runs={runs} />
        </div>
      )}
    </div>
  );
}
