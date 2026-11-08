/**
 * File: RunListPage.tsx
 * The Execution console's run list. Every row is a real run from `GET /api/v1/runs`; filtering and
 * paging are done by the server (status, workflow, project, dates; `nextCursor` for "Load more"), and
 * nothing is merged across projects on the client. The filters live in the URL, so a link, a reload,
 * or Back from a run restores exactly this view.
 *
 * Takes an optional `projectId`: the standalone `/runs` route is cross-project and offers an explicit
 * "All projects" choice; a Project's own Runs tab passes its project, which fixes the list to it.
 */
import { useState } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { RunTable } from '../components/RunTable';
import { StartRunDialog } from '../components/StartRunDialog';
import { IconPlus } from '../components/icons';
import { PERMISSIONS, useHasPermission } from '../auth/permissions';
import {
  RUN_STATUS_OPTIONS,
  dateRangeProblem,
  readFilterParams,
  toRunListFilter,
  withFilterParam,
  type RunFilterParams,
} from '../components/runFilters';
import { useProjects } from '../hooks/useProjects';
import { useWorkflowOptions } from '../hooks/useWorkflowOptions';
import { useWorkflowRuns } from '../hooks/useWorkflowRuns';

/** Rows requested per page. */
const PAGE_SIZE = 50;

/**
 * Renders the run list page: filters, a dense table, "Load more", and a Start-run action, with
 * explicit loading, empty, error and permission-denied states.
 * @param projectId Optional project that fixes the list (a Project's Runs tab); null/absent = cross-project.
 * @returns The page element.
 * @remarks
 * Steps:
 * 1. Read the filters from the URL; a fixed `projectId` overrides the URL's.
 * 2. Ask the server for page one of that filter (`useWorkflowRuns`); "Load more" asks for the next.
 * 3. Changing a filter writes it to the URL, which restarts the list from page one.
 * 4. A back-to-front date range is explained and not sent (the Gateway would answer 400).
 */
export function RunListPage({ projectId = null }: { projectId?: string | null } = {}) {
  const [searchParams, setSearchParams] = useSearchParams();
  const location = useLocation();
  const navigate = useNavigate();
  // Start run needs runs.start (UX only; the Gateway re-checks).
  const canStart = useHasPermission(PERMISSIONS.runsStart);
  const params = readFilterParams(searchParams);
  const rangeProblem = dateRangeProblem(params);
  const filter = toRunListFilter(params, projectId);
  const { runs, isLoading, isLoadingMore, error, hasMore, loadMore, refresh } = useWorkflowRuns(PAGE_SIZE, filter, !rangeProblem);
  const { projects } = useProjects();
  const scopeProjectId = projectId ?? (params.projectId || null);
  const { workflows } = useWorkflowOptions(scopeProjectId);
  const [showStart, setShowStart] = useState(false);

  const anyFilter = Boolean(params.status || params.workflowId || params.from || params.to || (!projectId && params.projectId));
  const backTo = `${location.pathname}${location.search}`;

  /** Writes one filter to the URL (replace, so each tweak is not a Back-button step). */
  function setFilter(key: keyof RunFilterParams, value: string): void {
    setSearchParams(withFilterParam(searchParams, key, value), { replace: true });
  }

  /** Drops every run filter but keeps unrelated parameters such as a project page's tab. */
  function clearFilters(): void {
    let next = new URLSearchParams(searchParams);
    for (const key of ['status', 'workflowId', 'projectId', 'from', 'to'] as const) next = withFilterParam(next, key, '');
    setSearchParams(next, { replace: true });
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <h1 className="text-xl font-display font-semibold text-ink">Runs</h1>
        <div className="flex items-center gap-2">
          <button type="button" onClick={refresh} className="btn-secondary">
            Refresh
          </button>
          {canStart && (
            <button type="button" onClick={() => setShowStart(true)} className="btn-primary">
              <IconPlus size={14} />
              Start run
            </button>
          )}
        </div>
      </div>

      <form className="flex flex-wrap items-end gap-3" aria-label="Run filters" onSubmit={(e) => e.preventDefault()}>
        <div>
          <label className="field-label" htmlFor="run-filter-status">
            Status
          </label>
          <select id="run-filter-status" className="field-input" value={params.status} onChange={(e) => setFilter('status', e.target.value)}>
            <option value="">All statuses</option>
            {RUN_STATUS_OPTIONS.map((s) => (
              <option key={s} value={s}>
                {s}
              </option>
            ))}
          </select>
        </div>
        {!projectId && (
          <div>
            <label className="field-label" htmlFor="run-filter-project">
              Project
            </label>
            <select id="run-filter-project" className="field-input" value={params.projectId} onChange={(e) => setFilter('projectId', e.target.value)}>
              <option value="">All projects</option>
              {projects.map((p) => (
                <option key={p.projectId} value={p.projectId}>
                  {p.name}
                </option>
              ))}
            </select>
          </div>
        )}
        <div>
          <label className="field-label" htmlFor="run-filter-workflow">
            Workflow
          </label>
          <select id="run-filter-workflow" className="field-input" value={params.workflowId} onChange={(e) => setFilter('workflowId', e.target.value)}>
            <option value="">All workflows</option>
            {workflows.map((w) => (
              <option key={w.workflowId} value={w.workflowId}>
                {w.name}
              </option>
            ))}
          </select>
        </div>
        <div>
          <label className="field-label" htmlFor="run-filter-from">
            From
          </label>
          <input id="run-filter-from" type="date" className="field-input" value={params.from} onChange={(e) => setFilter('from', e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor="run-filter-to">
            To
          </label>
          <input id="run-filter-to" type="date" className="field-input" value={params.to} onChange={(e) => setFilter('to', e.target.value)} />
        </div>
        {anyFilter && (
          <button type="button" onClick={clearFilters} className="btn-secondary">
            Clear filters
          </button>
        )}
      </form>

      {rangeProblem && (
        <p className="text-sm text-danger" role="alert">
          {rangeProblem}
        </p>
      )}

      {!rangeProblem && isLoading && <p className="text-ink-soft text-sm">Loading runs…</p>}
      {!rangeProblem && error && (
        <p className="text-danger text-sm" role="alert">
          {error.status === 403 ? 'You do not have permission to view runs.' : error.message}
        </p>
      )}
      {!rangeProblem && !isLoading && !error && runs.length === 0 && (
        <div className="rounded-md border border-line bg-surface p-4 text-sm text-ink-soft" role="status">
          {anyFilter ? (
            <>
              No runs match these filters.{' '}
              <button type="button" onClick={clearFilters} className="text-accent underline">
                Clear filters
              </button>
            </>
          ) : (
            canStart ? 'No runs yet. Use Start run to run a workflow.' : 'No runs yet.'
          )}
        </div>
      )}
      {!rangeProblem && !isLoading && runs.length > 0 && (
        <div className="rounded-md border border-line bg-surface overflow-hidden">
          <RunTable runs={runs} backTo={backTo} hideProject={Boolean(projectId)} />
        </div>
      )}
      {!rangeProblem && !isLoading && hasMore && (
        <div>
          <button type="button" onClick={loadMore} disabled={isLoadingMore} className="btn-secondary">
            {isLoadingMore ? 'Loading…' : 'Load more'}
          </button>
        </div>
      )}

      {showStart && (
        <StartRunDialog
          projectId={scopeProjectId}
          onClose={() => setShowStart(false)}
          onStarted={(runId) => {
            setShowStart(false);
            navigate(`/runs/${runId}`, { state: { from: backTo } });
          }}
        />
      )}
    </div>
  );
}
