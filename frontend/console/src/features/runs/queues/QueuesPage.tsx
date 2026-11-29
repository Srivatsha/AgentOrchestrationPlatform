/**
 * File: QueuesPage.tsx
 * Updated 2026-11-28 (build-queue-dispatch): the page and its tab say "Work queues" (workflow data queues, not the machine queues); item list, filters, detail and CSV export are in QueueItemsPanel.
 * The Queues module: list/create queues, expand a row to see its items, add an item -- against
 * the real build-queues-service (Tier 4) endpoints, including the real claim-race fix proven in
 * `EfQueueConsumer.cs`.
 *
 * Updated 2026-11-11 (build-project-scoping): the standalone route has a project selector backed by the URL (`?projectId=`), with an explicit "All projects".
 * Added 2026-10-30 (flat project scoping): takes an optional `projectId` prop, same precedent as
 * AssetsPage.tsx - the standalone `/queues` route renders this unfiltered; a Project's own Queues
 * tab renders it scoped to that project, for both listing and new-queue creation.
 *
 * Updated 2026-11-08 (build-queue-operations): shows the abandoned count and refreshes the counts after an
 * item is added or re-queued in the expanded panel.
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar, EmptyState and the shared Button.
 *
 * Updated 2026-11-08 (build-console-permission-gating): New queue shows only when the permission matrix allows `queue.create`; without it the page shows a read-only note.
 * Updated 2026-11-15 (build-console-nav-consolidation): the page is now the Queues tab of Runs (`/runs?tab=queues`), not its own route. A `sharedOnly`
 * prop shows only tenant-wide queues (no project), for the "Shared" scope, with no project selector; New queue then creates a shared queue.
 * Updated 2026-11-25 (polish final): the queue list is paged with the shared Pager. The queues API returns the whole list (no paging), so it is paged
 * client-side over the loaded rows (URL parameters `queues-page` and `queues-pageSize`; the page resets when the project scope changes).
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/queues`).
 */
import { useState } from 'react';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { ProjectDropdown } from '@/shared/ui/ProjectDropdown';
import { useQueues } from '@/shared/hooks/useQueues';
import { useClients } from '@/shared/api/ClientProvider';
import { Button, EmptyState, PageHeader, Pager, ReadOnlyNote, Toolbar, usePaging } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { QueueItemsPanel } from './QueueItemsPanel';
import { IconChevronDown, IconChevronRight, IconPlus, IconQueues } from '@/shared/ui/icons';
import { ApiError } from '@/shared/api/errors';
import { useCanDo, useIsReadOnly } from '@/features/auth/permissionMatrix';

/**
 * The Queues module page.
 * @param projectId Optional fixed project scope (a Project's Queues tab); null on the standalone route, where the URL's `projectId` applies.
 * @remarks
 * Steps:
 * 1. Resolve the scope: the fixed prop, else the URL's `projectId`, else All projects (null). Standalone shows a project selector. Load the queue list from the server for that scope (All projects is an unscoped query, never merged here) with its counts.
 * 2. Render one expandable row per queue; the open row shows its items panel, which refreshes the counts on change.
 * 3. Offer "New queue" (a dialog that creates through `handleCreate`) only when `queue.create` is allowed; when it is known not to be, show a read-only note instead.
 */
export function QueuesPage({
  projectId: fixedProjectId = null,
  sharedOnly = false,
}: { projectId?: string | null; sharedOnly?: boolean } = {}) {
  const urlScope = useProjectScope();
  // The Shared view is the tenant-wide queues (no project): the scope is forced to none, and the list is narrowed to project-less rows below.
  const projectId = sharedOnly ? null : (fixedProjectId ?? urlScope.projectId);
  const { queues: fetchedQueues, isLoading, error, refresh } = useQueues(projectId);
  const queues = sharedOnly ? fetchedQueues.filter((q) => q.projectId === null) : fetchedQueues;
  const paging = usePaging(queues.length, { paramPrefix: 'queues-', resetKey: `${projectId ?? ''}|${sharedOnly}` });
  const { queueClient } = useClients();
  const canCreate = useCanDo('queue.create');
  const readOnly = useIsReadOnly(['queue.create']);
  const [expanded, setExpanded] = useState<string | null>(null);
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [maxRetries, setMaxRetries] = useState('3');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  /**
   * Creates a queue from the dialog fields.
   * @remarks
   * Steps:
   * 1. Clear any previous form error and mark the form as submitting.
   * 2. Call `createQueue` with the trimmed name, the retry count (0 if not a number) and the project scope.
   * 3. On success close the dialog, reset the fields and refresh the queue list.
   * 4. On failure keep the dialog open and show the API message (or a generic one).
   * 5. Always clear the submitting flag.
   */
  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      await queueClient.createQueue(name.trim(), Number(maxRetries) || 0, projectId);
      setShowCreate(false);
      setName('');
      setMaxRetries('3');
      refresh();
    } catch (e) {
      setFormError(e instanceof ApiError ? e.message : 'Failed to create queue.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="queues"
        title="Work queues"
        subtitle="Work queues of workflow data: dispatcher workflows add items, performer workflows handle them, summaries read them back."
        className="mb-0"
        actions={
          <>
            {!fixedProjectId && !sharedOnly && <ProjectDropdown />}
            {canCreate && (
              <Toolbar label="Work queue actions">
                <Button variant="primary" onClick={() => setShowCreate(true)}>
                  <IconPlus size={16} />
                  New work queue
                </Button>
              </Toolbar>
            )}
          </>
        }
      />

      {readOnly && <ReadOnlyNote>You can view work queues, but your personas do not allow creating them.</ReadOnlyNote>}

      {isLoading && <p className="text-sm text-ink-soft">Loading work queues…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && queues.length === 0 && (
        <EmptyState
          icon={<IconQueues size={28} />}
          title="No work queues yet"
          description="Create one to start distributing work items."
        />
      )}

      {queues.length > 0 && (
        <div className="flex flex-col gap-2">
          {paging.slice(queues).map((q) => {
            const isOpen = expanded === q.queueId;
            return (
              <div key={q.queueId} className="overflow-hidden rounded-md border border-line bg-surface">
                <button
                  type="button"
                  onClick={() => setExpanded(isOpen ? null : q.queueId)}
                  className="flex w-full items-center justify-between px-4 py-3 text-left hover:bg-surface-2"
                >
                  <div className="flex items-center gap-2.5">
                    {isOpen ? <IconChevronDown size={16} className="text-ink-muted" /> : <IconChevronRight size={16} className="text-ink-muted" />}
                    <span className="font-medium text-ink">{q.name}</span>
                    <span className="text-xs text-ink-muted">max {q.maxRetries} retries</span>
                  </div>
                  <div className="flex items-center gap-4 text-xs">
                    <span className="text-accent">{q.newCount} new</span>
                    <span className="text-warning">{q.inProgressCount} in progress</span>
                    <span className="text-success">{q.successfulCount} done</span>
                    {q.failedCount > 0 && <span className="text-danger">{q.failedCount} failed</span>}
                    {q.abandonedCount > 0 && <span className="text-ink-muted">{q.abandonedCount} abandoned</span>}
                  </div>
                </button>
                {isOpen && <QueueItemsPanel queueId={q.queueId} onChanged={refresh} />}
              </div>
            );
          })}
        </div>
      )}
      {queues.length > 0 && <Pager paging={paging} label="Queues pages" />}

      {showCreate && (
        <Dialog title="New work queue" onClose={() => setShowCreate(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="queue-name">
                Name
              </label>
              <input id="queue-name" className="field-input" value={name} onChange={(e) => setName(e.target.value)} autoFocus />
            </div>
            <div>
              <label className="field-label" htmlFor="queue-max-retries">
                Max retries
              </label>
              <input
                id="queue-max-retries"
                type="number"
                min={0}
                className="field-input"
                value={maxRetries}
                onChange={(e) => setMaxRetries(e.target.value)}
              />
            </div>
            {formError && (
              <p className="text-sm text-danger" role="alert">
                {formError}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <Button onClick={() => setShowCreate(false)}>Cancel</Button>
              <Button variant="primary" disabled={!name.trim() || submitting} onClick={handleCreate}>
                {submitting ? 'Creating…' : 'Create work queue'}
              </Button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
