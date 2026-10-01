/**
 * File: RunListPage.tsx
 * MOCK-BACKED: `GET /api/v1/runs` does not exist on the real gateway yet (the paged list §1
 * specifies was never built, per §3's own scope -- logged in `.claude/build-status.md`'s
 * `build-console-ui` row and its 2026-10-01 Escalation log entry). `useWorkflowRuns` calls the real contract's URL
 * unconditionally; in this environment that call is intercepted by MSW (see
 * `src/api/mocks/handlers.ts`) rather than silently failing. Four of the rows this page renders
 * ARE real `execution.RunHistory` rows under the dev tenant -- clicking one opens the real,
 * server-backed run-detail page.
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

      <p className="text-xs text-ink-muted" role="note">
        This list is backed by a mock -- the gateway has no paged run-list endpoint yet. Open a run to see real,
        server-backed detail.
      </p>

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
