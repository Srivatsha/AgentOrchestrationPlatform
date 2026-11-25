/**
 * File: WorkflowStudioListPage.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). The Workflow Studio landing page, as in the approved mockup: a white
 * header (title, purpose, New workflow at the top right), a filter card (Project, Status, Search) and a table card with one row per
 * workflow: Workflow, Project, Live in, Draft, Last edited and Runs (7 days). Clicking a workflow opens the canvas at
 * `/workflow-studio?workflowId=...` (the route the canvas has always used, so every existing deep link still works).
 *
 * Data is only what the Console already reads: the release overview (name, project, latest draft, what is live where; the same
 * source as Environments), and the runs list for the 7-day count. "Last edited" is when the newest saved version was made;
 * the overview carries no later edit time. New workflow reuses the existing create flow (same client, dialog fields and
 * name-conflict message) and opens the new workflow on the canvas. The Project filter is the URL project scope; Status and
 * Search are URL parameters too (`status`, `q`), so a link or Back restores them.
 * Updated 2026-11-25 (polish final): the rows are paged with the shared Pager (client-side over the loaded overview rows: the overview
 * is read 100 at a time with Load more); a filter change returns to page 1.
 */
import { useMemo, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '@/features/auth/AuthContext';
import { useCanDo } from '@/features/auth/permissionMatrix';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { formatWhen } from '@/features/release/components/versionFormat';
import type { ReleaseOverviewItemDto } from '@/features/release/api/releaseOverviewClient';
import { useReleaseOverview } from '@/features/release/useReleaseOverview';
import { ApiError } from '@/shared/api/errors';
import { useProjects } from '@/shared/hooks/useProjects';
import { Button, EmptyState, PageHeader, Pager, StatusChip, Toolbar, usePaging } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { IconCheckCircle, IconEdit, IconPlus, IconSearch, IconStudio } from '@/shared/ui/icons';
import { HttpWorkflowDefinitionClient } from '../api/workflowDefinitionClient';
import { useRunCountsLast7Days } from '../hooks/useRunCountsLast7Days';

/** Workflows requested per overview page. */
const PAGE_SIZE = 100;

const client = new HttpWorkflowDefinitionClient();

/** A row's status: live somewhere, or only a draft so far. */
export type WorkflowListStatus = 'live' | 'draft';

/** The status filter choices. */
type StatusFilter = 'all' | WorkflowListStatus;

/**
 * Decides a workflow's status.
 * @param item The overview row.
 * @returns `live` when any environment has a version live, otherwise `draft`.
 */
export function statusOf(item: ReleaseOverviewItemDto): WorkflowListStatus {
  return item.environments.some((e) => e.versionNumber !== null) ? 'live' : 'draft';
}

/**
 * The "Live in" text.
 * @param item The overview row.
 * @returns For example `Dev v8 · Staging v7`, or null when nothing is live.
 */
export function liveInText(item: ReleaseOverviewItemDto): string | null {
  const parts = item.environments.filter((e) => e.versionNumber !== null).map((e) => `${e.environment} v${e.versionNumber}`);
  return parts.length > 0 ? parts.join(' · ') : null;
}

/**
 * Renders the Workflow Studio list.
 * @returns The page element, with loading, empty, error and no-match states.
 * @remarks
 * Steps:
 * 1. Read the project scope from the URL; load that project's overview rows and the 7-day run counts.
 * 2. Filter the loaded rows by status and by search text (name or project).
 * 3. Render one row per workflow; the name opens the canvas.
 * 4. New workflow (author permission) opens the create dialog and, on success, opens the new workflow on the canvas.
 */
export function WorkflowStudioListPage() {
  const navigate = useNavigate();
  const { session } = useAuth();
  const canAuthor = useCanDo('workflow.author');
  const { projectId, setProjectId } = useProjectScope();
  const { projects } = useProjects();
  const { items, isLoading, error, hasMore, loadMore, isLoadingMore } = useReleaseOverview(PAGE_SIZE, projectId);
  const { counts, partial } = useRunCountsLast7Days(projectId);
  const [searchParams, setSearchParams] = useSearchParams();
  const statusParam = searchParams.get('status');
  const status: StatusFilter = statusParam === 'live' || statusParam === 'draft' ? statusParam : 'all';
  const search = searchParams.get('q') ?? '';

  /** Writes one filter to the URL (replace, so each tweak is not a Back step); an empty or default value removes the parameter. */
  function setFilter(key: 'status' | 'q', value: string): void {
    const next = new URLSearchParams(searchParams);
    if (value && value !== 'all') next.set(key, value);
    else next.delete(key);
    setSearchParams(next, { replace: true });
  }

  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  /** The project the new workflow is created in: required, prefilled from the Project filter (a workflow cannot be moved into a project later). */
  const [newProjectId, setNewProjectId] = useState<string>('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  /** The project's display name for a row; falls back to the id, or a dash for a workflow with no project. */
  const projectName = (item: ReleaseOverviewItemDto): string => item.projectName ?? (item.projectId ? (projects.find((p) => p.projectId === item.projectId)?.name ?? item.projectId) : '—');

  const rows = useMemo(() => {
    const q = search.trim().toLowerCase();
    return items.filter((item) => {
      if (status !== 'all' && statusOf(item) !== status) return false;
      if (!q) return true;
      return item.name.toLowerCase().includes(q) || (item.projectName ?? '').toLowerCase().includes(q);
    });
  }, [items, status, search]);
  const paging = usePaging(rows.length, { resetKey: `${projectId ?? ''}|${status}|${search}` });

  /** The canvas URL for a workflow, keeping the project scope. */
  const canvasHref = (workflowId: string): string => `/workflow-studio?workflowId=${encodeURIComponent(workflowId)}${projectId ? `&projectId=${encodeURIComponent(projectId)}` : ''}`;

  /** Creates the workflow with the existing client, then opens it on the canvas; a name conflict is shown plainly. */
  async function handleCreate(): Promise<void> {
    setFormError(null);
    setSubmitting(true);
    try {
      const { workflowId } = await client.createWorkflow(name.trim(), description.trim() || null, newProjectId, session?.userId ?? '');
      setShowCreate(false);
      setName('');
      setDescription('');
      navigate(`/workflow-studio?workflowId=${encodeURIComponent(workflowId)}&projectId=${encodeURIComponent(newProjectId)}`);
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) setFormError("That name isn't available here. Choose a different name.");
      else setFormError(e instanceof ApiError ? e.message : 'Failed to create workflow.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="workflow-studio"
        title="Workflow Studio"
        subtitle="Your workflows. Open one to edit it on the canvas."
        className="mb-0"
        actions={
          canAuthor ? (
            <Toolbar label="Studio actions">
              <Button
                variant="primary"
                onClick={() => {
                  setNewProjectId(projectId ?? '');
                  setShowCreate(true);
                }}
              >
                <IconPlus size={14} />
                New workflow
              </Button>
            </Toolbar>
          ) : undefined
        }
      />

      <form aria-label="Workflow filters" onSubmit={(e) => e.preventDefault()}>
        <Toolbar label="Workflow filter controls" className="filter-card">
          <div>
            <label className="field-label" htmlFor="studio-filter-project">
              Project
            </label>
            <select id="studio-filter-project" className="field-input" value={projectId ?? ''} onChange={(e) => setProjectId(e.target.value || null)}>
              <option value="">All projects</option>
              {projects.map((p) => (
                <option key={p.projectId} value={p.projectId}>
                  {p.name}
                </option>
              ))}
            </select>
          </div>
          <div>
            <label className="field-label" htmlFor="studio-filter-status">
              Status
            </label>
            <select id="studio-filter-status" className="field-input" value={status} onChange={(e) => setFilter('status', e.target.value)}>
              <option value="all">All</option>
              <option value="live">Live</option>
              <option value="draft">Draft only</option>
            </select>
          </div>
          <div className="min-w-[14rem] flex-1">
            <label className="field-label" htmlFor="studio-filter-search">
              Search
            </label>
            <input id="studio-filter-search" type="search" className="field-input" placeholder="Search workflows" value={search} onChange={(e) => setFilter('q', e.target.value)} />
          </div>
        </Toolbar>
      </form>

      {isLoading && <p className="text-sm text-ink-soft">Loading workflows…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.status === 403 ? 'You do not have permission to view workflows.' : error.message}
        </p>
      )}
      {!isLoading && !error && items.length === 0 && (
        <EmptyState
          icon={<IconStudio size={28} />}
          title="No workflows yet"
          description={projectId ? 'No workflows in this project yet.' : 'Create one to start authoring on the canvas.'}
        />
      )}
      {!isLoading && items.length > 0 && rows.length === 0 && (
        <p className="rounded-md border border-line bg-surface p-4 text-sm text-ink-soft" role="status">
          <IconSearch size={14} aria-hidden="true" className="mr-1 inline" />
          No workflows match these filters.
        </p>
      )}
      {rows.length > 0 && (
        <div className="table-card">
          <table className="data-table">
            <caption className="sr-only">Workflows</caption>
            <thead>
              <tr>
                <th scope="col">Workflow</th>
                <th scope="col">Project</th>
                <th scope="col">Live in</th>
                <th scope="col">Draft</th>
                <th scope="col">Last edited</th>
                <th scope="col">Runs (7 days)</th>
              </tr>
            </thead>
            <tbody>
              {paging.slice(rows).map((item) => {
                const live = liveInText(item);
                const aheadOfLive = item.environments.some((e) => e.draftAheadOfLive);
                const runs = counts ? (counts.get(item.workflowId) ?? 0) : null;
                return (
                  <tr key={item.workflowId} data-testid={`workflow-row-${item.workflowId}`}>
                    <td>
                      <span className="flex flex-wrap items-center gap-2">
                        <Link to={canvasHref(item.workflowId)} className="inline-flex items-center gap-1.5 font-medium text-accent hover:underline focus-visible:underline">
                          <IconStudio size={14} aria-hidden="true" className="flex-none text-ink-muted" />
                          {item.name}
                        </Link>
                        {statusOf(item) === 'live' ? (
                          <StatusChip label="Live" tone="success" icon={<IconCheckCircle size={12} />} />
                        ) : (
                          <StatusChip label="Draft only" tone="warning" icon={<IconEdit size={12} />} />
                        )}
                      </span>
                    </td>
                    <td className="text-ink-soft">{projectName(item)}</td>
                    <td className="text-ink-soft">{live ?? <span className="text-ink-muted">Not live</span>}</td>
                    <td className="text-ink-soft">
                      {item.latestDraft && (aheadOfLive || !live) ? `Draft v${item.latestDraft.versionNumber}` : <span className="text-ink-muted">—</span>}
                    </td>
                    <td className="text-ink-soft">{item.latestDraft ? formatWhen(item.latestDraft.createdAtUtc) : '—'}</td>
                    <td className="tabular-nums text-ink-soft">{runs === null ? '—' : partial ? `${runs}+` : runs}</td>
                  </tr>
                );
              })}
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

      {showCreate && (
        <Dialog title="New workflow" onClose={() => setShowCreate(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="workflow-name">
                Name
              </label>
              <input id="workflow-name" className="field-input" value={name} onChange={(e) => setName(e.target.value)} autoFocus />
            </div>
            <div>
              <label className="field-label" htmlFor="workflow-project">
                Project
              </label>
              <select id="workflow-project" className="field-select" value={newProjectId} onChange={(e) => setNewProjectId(e.target.value)}>
                <option value="">Choose a project…</option>
                {projects.map((p) => (
                  <option key={p.projectId} value={p.projectId}>
                    {p.name}
                  </option>
                ))}
              </select>
            </div>
            <div>
              <label className="field-label" htmlFor="workflow-description">
                Description (optional)
              </label>
              <textarea id="workflow-description" className="field-input" rows={2} value={description} onChange={(e) => setDescription(e.target.value)} />
            </div>
            {formError && (
              <p className="text-sm text-danger" role="alert">
                {formError}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <button type="button" className="btn-secondary" onClick={() => setShowCreate(false)}>
                Cancel
              </button>
              <button type="button" className="btn-primary" disabled={!name.trim() || !newProjectId || submitting} onClick={() => void handleCreate()}>
                {submitting ? 'Creating…' : 'Create workflow'}
              </button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
