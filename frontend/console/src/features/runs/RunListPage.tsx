/**
 * File: RunListPage.tsx
 * The Execution console's run list. Every row is a real run from `GET /api/v1/runs`; filtering and
 * paging are done by the server (status, workflow, project, dates; `nextCursor` for "Load more"), and
 * nothing is merged across projects on the client. The filters live in the URL, so a link, a reload,
 * or Back from a run restores exactly this view.
 *
 * Takes an optional `projectId`: the standalone `/runs` route is cross-project and offers an explicit
 * "All projects" choice; a Project's own Runs tab passes its project, which fixes the list to it.
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar and the shared Button.
 * Updated 2026-11-08 (build-console-design-system review): Clear filters is a ghost small button.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/runs`).
 */
import { useState } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { Button, PageHeader, Pager, Toolbar } from '@/shared/ui';
import { workflowOptionLabel } from '@/shared/ui/WorkflowNameWithProject';
import { RunTable } from './RunTable';
import { StartRunDialog } from './StartRunDialog';
import { IconPlus } from '@/shared/ui/icons';
import { useCanDo } from '@/features/auth/permissionMatrix';
import {
  RUN_STATUS_OPTIONS,
  STARTED_BY_OPTIONS,
  dateRangeProblem,
  readFilterParams,
  toRunListFilter,
  withFilterParam,
  type RunFilterParams,
} from './runFilters';
import { useProjects } from '@/shared/hooks/useProjects';
import { useWorkflowOptions } from './hooks/useWorkflowOptions';
import { useWorkflowRuns } from './hooks/useWorkflowRuns';

/** Rows requested per page when the URL names no page size. */
const PAGE_SIZE = 50;

/**
 * Renders the run list page: filters, a dense table, the shared Pager (rows per page, page, first/previous/next/last), and a Start-run action, with
 * explicit loading, empty, error and permission-denied states.
 * @param projectId Optional project that fixes the list (a Project's Runs tab); null/absent = cross-project.
 * @returns The page element.
 * @remarks
 * Steps:
 * 1. Read the filters from the URL; a fixed `projectId` overrides the URL's.
 * 2. Ask the server for the page the URL names (`useWorkflowRuns`, `page` and `pageSize` in the URL); the Pager changes it.
 * 3. Changing a filter writes it to the URL, which returns the list to page one.
 * 4. A back-to-front date range is explained and not sent (the Gateway would answer 400).
 */
export function RunListPage({ projectId = null }: { projectId?: string | null } = {}) {
  const [searchParams, setSearchParams] = useSearchParams();
  const location = useLocation();
  const navigate = useNavigate();
  // Start run needs the run-start permission (UX only; the Gateway re-checks).
  const canStart = useCanDo('run.start');
  const params = readFilterParams(searchParams);
  const rangeProblem = dateRangeProblem(params);
  const filter = toRunListFilter(params, projectId);
  const { runs, isLoading, error, paging, refresh } = useWorkflowRuns(PAGE_SIZE, filter, !rangeProblem);
  const { projects } = useProjects();
  const scopeProjectId = projectId ?? (params.projectId || null);
  const { workflows } = useWorkflowOptions(scopeProjectId);
  const [showStart, setShowStart] = useState(false);

  const anyFilter = Boolean(params.status || params.workflowId || params.from || params.to || params.startedByKind || (!projectId && params.projectId));
  const backTo = `${location.pathname}${location.search}`;

  /** Writes one filter to the URL (replace, so each tweak is not a Back-button step). */
  function setFilter(key: keyof RunFilterParams, value: string): void {
    setSearchParams(withFilterParam(searchParams, key, value), { replace: true });
  }

  /** Drops every run filter but keeps unrelated parameters such as a project page's tab. */
  function clearFilters(): void {
    let next = new URLSearchParams(searchParams);
    for (const key of ['status', 'workflowId', 'projectId', 'from', 'to', 'startedByKind'] as const) next = withFilterParam(next, key, '');
    setSearchParams(next, { replace: true });
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="runs"
        title="Runs"
        subtitle="Every run of your workflows with its current state. Open one to see each step."
        embedded={projectId !== null}
        className={projectId !== null ? '' : 'mb-0'}
        actions={
          <Toolbar label="Run actions">
            <Button onClick={refresh}>Refresh</Button>
            {canStart && (
              <Button variant="primary" onClick={() => setShowStart(true)}>
                <IconPlus size={14} />
                Start run
              </Button>
            )}
          </Toolbar>
        }
      />

      <form aria-label="Run filters" onSubmit={(e) => e.preventDefault()}>
        <Toolbar label="Run filter controls" className="filter-card">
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
                {workflowOptionLabel(w.name, w.projectName)}
              </option>
            ))}
          </select>
        </div>
        <div>
          <label className="field-label" htmlFor="run-filter-started-by">
            Started by
          </label>
          <select id="run-filter-started-by" className="field-input" value={params.startedByKind} onChange={(e) => setFilter('startedByKind', e.target.value)}>
            {STARTED_BY_OPTIONS.map((o) => (
              <option key={o.value} value={o.value}>
                {o.label}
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
          <Button onClick={clearFilters}>Clear filters</Button>
        )}
        </Toolbar>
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
              <button type="button" onClick={clearFilters} className="btn-ghost btn-sm text-accent">
                Clear filters
              </button>
            </>
          ) : (
            canStart ? 'No runs yet. Use Start run to run a workflow.' : 'No runs yet.'
          )}
        </div>
      )}
      {!rangeProblem && !isLoading && runs.length > 0 && (
        <div className="table-card">
          <RunTable runs={runs} backTo={backTo} hideProject={Boolean(projectId)} />
        </div>
      )}
      {!rangeProblem && !isLoading && runs.length > 0 && (
        <Pager paging={paging} label="Runs pages" />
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
