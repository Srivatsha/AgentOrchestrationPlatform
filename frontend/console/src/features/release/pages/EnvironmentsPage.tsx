/**
 * File: EnvironmentsPage.tsx
 * Release > Environments: one row per workflow, one column per environment, showing what is live
 * where. The columns are whatever the Registry's overview returns (never hard-coded), the project
 * filter lives in the URL with an explicit "All projects", and "Load more" follows the server's
 * `nextCursor`. Each row links to the workflow's release page and back to its draft in Studio.
 *
 * "Newer draft" marker (condition C2): there is no persisted pending promotion yet (promotion
 * requests arrive with `build-promotion-review`), so the ONLY marker shown is what the data supports:
 * the latest draft is newer than the version live in that environment. It is labelled exactly that
 * and never "Pending approval".
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar and the shared Button.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/environments`).
 */
import { Link, useSearchParams } from 'react-router-dom';
import { Button, PageHeader, Pager, Toolbar, usePaging } from '@/shared/ui';
import { useProjects } from '@/shared/hooks/useProjects';
import { authorLabel, formatWhen } from '../components/versionFormat';
import type { EnvironmentLiveDto, ReleaseOverviewItemDto } from '../api/releaseOverviewClient';
import { useReleaseOverview } from '../useReleaseOverview';

/** Rows requested per page. */
const PAGE_SIZE = 50;

/** URL parameter that holds the project filter. */
const PROJECT_PARAM = 'projectId';

/**
 * One environment cell: the live version with who/when, or "Not live", plus the "Newer draft" marker.
 * @param props `live` is this workflow's state in the environment (undefined if the server omitted it).
 * @returns The cell's content.
 */
function EnvironmentCell({ live, environment }: { live: EnvironmentLiveDto | undefined; environment: string }) {
  if (!live || live.versionNumber === null) {
    return (
      <span className="text-ink-muted" data-testid={`cell-${environment}`}>
        Not live
      </span>
    );
  }
  return (
    <div className="flex flex-col gap-0.5" data-testid={`cell-${environment}`}>
      <span className="flex items-center gap-1.5">
        <span className="font-medium text-ink">v{live.versionNumber}</span>
        {live.draftAheadOfLive && (
          <span
            className="rounded-sm bg-warning-tint px-1.5 py-0.5 text-[11px] text-ink"
            title="A draft saved after this live version exists. It is not live and is not waiting for approval."
          >
            Newer draft
          </span>
        )}
      </span>
      <span className="text-[11px] text-ink-muted">
        {formatWhen(live.promotedAtUtc)}
        {live.promotedBy ? ` by ${authorLabel(live.promotedByDisplayName, live.promotedBy)}` : ''}
      </span>
    </div>
  );
}

/**
 * One workflow row of the table.
 * @param props The overview item, the environment order, and the project name to show.
 * @returns A table row.
 */
function WorkflowRow({ item, environments, projectName }: { item: ReleaseOverviewItemDto; environments: string[]; projectName: string }) {
  return (
    <tr>
      <td>
        <Link to={`/release/workflows/${encodeURIComponent(item.workflowId)}`} className="font-medium text-accent hover:underline focus-visible:underline">
          {item.name}
        </Link>
      </td>
      <td className="text-ink-soft">{projectName}</td>
      <td>
        {item.latestDraft ? (
          <span className="text-ink-soft">
            v{item.latestDraft.versionNumber} <span className="text-[11px] text-ink-muted">{formatWhen(item.latestDraft.createdAtUtc)}</span>
          </span>
        ) : (
          <span className="text-ink-muted">No draft</span>
        )}
      </td>
      {environments.map((env) => (
        <td key={env}>
          <EnvironmentCell live={item.environments.find((e) => e.environment === env)} environment={env} />
        </td>
      ))}
      <td>
        <Link to={`/workflow-studio?workflowId=${encodeURIComponent(item.workflowId)}`} className="text-accent hover:underline focus-visible:underline">
          Open in Studio
        </Link>
      </td>
    </tr>
  );
}

/**
 * Renders the Environments page with explicit loading, empty, error and permission-denied states.
 * @returns The page element.
 * @remarks
 * Steps:
 * 1. Read the project filter from the URL (empty = All projects).
 * 2. Ask the server for page one of that filter; "Load more" asks for the next.
 * 3. Render a column per environment the server returned, in its order.
 */
export function EnvironmentsPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const projectId = searchParams.get(PROJECT_PARAM) || null;
  const { items, environments, isLoading, isLoadingMore, error, hasMore, loadMore, refresh } = useReleaseOverview(PAGE_SIZE, projectId);
  const { projects } = useProjects();
  const paging = usePaging(items.length, { resetKey: projectId ?? '' });
  /** Resolves a project id to its display name for the Project column; falls back to the raw id while the project list has not loaded or if it is not in it, and to a dash for a workflow with no project. */
  const projectName = (id: string | null): string => (id ? (projects.find((p) => p.projectId === id)?.name ?? id) : '—');

  /** Writes the project filter to the URL (replace, so each change is not a Back step). */
  function setProject(value: string): void {
    const next = new URLSearchParams(searchParams);
    if (value) next.set(PROJECT_PARAM, value);
    else next.delete(PROJECT_PARAM);
    setSearchParams(next, { replace: true });
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="environments"
        title="Environments"
        subtitle="Which version of each workflow is live in each environment. Open a workflow to promote it."
        className="mb-0"
        actions={
          <Toolbar label="Environment actions">
            <Button onClick={refresh}>Refresh</Button>
          </Toolbar>
        }
      />

      <form aria-label="Environment filters" onSubmit={(e) => e.preventDefault()}>
        <Toolbar label="Environment filter controls" className="items-end gap-3">
        <div>
          <label className="field-label" htmlFor="env-filter-project">
            Project
          </label>
          <select id="env-filter-project" className="field-input" value={projectId ?? ''} onChange={(e) => setProject(e.target.value)}>
            <option value="">All projects</option>
            {projects.map((p) => (
              <option key={p.projectId} value={p.projectId}>
                {p.name}
              </option>
            ))}
          </select>
        </div>
        <p className="max-w-xl text-xs text-ink-muted">
          <span className="rounded-sm bg-warning-tint px-1.5 py-0.5 text-ink">Newer draft</span> means a draft was saved after the live version. It is not live and nothing is waiting for approval.
        </p>
        </Toolbar>
      </form>

      {isLoading && <p className="text-sm text-ink-soft">Loading environments…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.status === 403 ? 'You do not have permission to view environments.' : error.message}
        </p>
      )}
      {!isLoading && !error && items.length === 0 && (
        <div className="rounded-md border border-line bg-surface p-4 text-sm text-ink-soft" role="status">
          {projectId ? 'No workflows in this project yet.' : 'No workflows yet. Create one in Workflow Studio and it will appear here.'}
        </div>
      )}
      {!isLoading && items.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">What is live in each environment, per workflow</caption>
            <thead>
              <tr>
                <th scope="col">Workflow</th>
                <th scope="col">Project</th>
                <th scope="col">Latest draft</th>
                {environments.map((env) => (
                  <th key={env} scope="col">
                    {env}
                  </th>
                ))}
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {paging.slice(items).map((item) => (
                <WorkflowRow key={item.workflowId} item={item} environments={environments} projectName={item.projectName ?? projectName(item.projectId)} />
              ))}
            </tbody>
          </table>
          <Pager paging={paging} label="Workflows pages" className="border-t border-line px-3" />
        </div>
      )}
      {!isLoading && hasMore && (
        <div>
          <Button onClick={loadMore} disabled={isLoadingMore}>
            {isLoadingMore ? 'Loading…' : 'Load more'}
          </Button>
        </div>
      )}
    </div>
  );
}
