/**
 * File: QueueItemsPanel.tsx
 * The expanded, in-place item list for one work queue row on `QueuesPage` -- fetched on demand (only
 * when a queue is expanded), not pre-fetched for every queue on the page.
 *
 * Updated 2026-11-08 (build-queue-operations): server paging and a status filter, a re-queue action for Failed or Abandoned items, an add-item dialog, and live
 * reconciliation by item that never resets the page or filter (see `useQueueItems`).
 *
 * Updated 2026-11-20 (build-queue-consumer): the item's latest run is linked, and a last error is plain text, truncated with an expand control.
 *
 * Updated 2026-11-08 (build-console-design-system): the filter row is a shared `Toolbar`, buttons use the shared `Button`, and Add item and Re-queue are offered only to people
 * holding the queue-management permission (UX only: the Gateway still decides).
 *
 * Updated 2026-11-28 (build-queue-dispatch; mockup tab 4): the table has the columns Reference, Status, Batch, Added by (the run link and a source badge), Result (the result as
 * "key: value", or a failure's Business or System badge and reason code) and Updated; filters Status, Batch and Category; an Export CSV button that keeps those filters; and each
 * reference opens the item's detail (content-free metadata, attempts, output) in place. Every value is drawn as plain text.
 */
import { useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { useClients } from '@/shared/api/ClientProvider';
import { useQueueItems } from '../hooks/useQueueItems';
import { ApiError } from '@/shared/api/errors';
import type { QueueFailureCategory, QueueItemStatus, QueueItemSummary } from '@/shared/api/IQueueClient';
import { Dialog } from '@/shared/ui/Dialog';
import { IconPlus } from '@/shared/ui/icons';
import { Button, Pager, Toolbar, ToolbarGroup, pagingFrom } from '@/shared/ui';
import { ACTION_PERMISSIONS, useCanDo } from '@/features/auth/permissionMatrix';
import { ItemErrorText } from './ItemErrorText';
import { QueueExportButton } from './QueueExportButton';
import { QueueItemDetail } from './QueueItemDetail';
import { QueueResultCell } from './QueueResultCell';
import { shortRunLabel, sourceBadge } from './queueItemView';

const STATUS_TONE: Record<QueueItemSummary['statusName'], string> = {
  New: 'bg-accent-tint text-accent',
  InProgress: 'bg-warning-tint text-warning',
  Successful: 'bg-success-tint text-success',
  Failed: 'bg-danger-tint text-danger',
  Abandoned: 'bg-surface-2 text-ink-muted',
};

const STATUSES: QueueItemStatus[] = ['New', 'InProgress', 'Successful', 'Failed', 'Abandoned'];
/** Rows per page. */
export const QUEUE_ITEMS_PAGE_SIZE = 25;

/**
 * Turns a failed re-queue or add-item call into a sentence the user can act on.
 * @param e The thrown value.
 * @param action What was being attempted, e.g. "re-queue this item".
 * @returns The message to show in an alert.
 * @remarks
 * Steps: 403 names the missing permission; 409 says the item is not re-queueable; 404 says it is gone;
 * anything else shows the server's message, or a generic one.
 */
function describeFailure(e: unknown, action: string): string {
  if (e instanceof ApiError) {
    if (e.status === 403) return `You do not have permission (${ACTION_PERMISSIONS['queue.addItem']}) to ${action}.`;
    if (e.status === 409) return `This item is no longer Failed or Abandoned, so it was not re-queued. The list has been refreshed.`;
    if (e.status === 404) return `This item no longer exists in this queue.`;
    return e.message;
  }
  return `Could not ${action}.`;
}

/** Formats the Updated cell: the end time when the item ended, else its start, else when it was added. */
function updatedText(item: QueueItemSummary): string {
  return new Date(item.endedAt ?? item.startedAt ?? item.createdAt).toLocaleString();
}

/**
 * The "Added by" cell: the run link and the source badge.
 * @param item The item.
 * @param scopeProjectId The selected project, kept in the run link.
 */
function AddedByCell({ item, scopeProjectId }: { item: QueueItemSummary; scopeProjectId: string | null }) {
  const runId = item.addedBy?.runId ?? item.addedByRunId ?? null;
  const badge = sourceBadge(item.addedBy?.source ?? item.inputMetadata?.source ?? (runId ? 'workflow' : null));
  return (
    <span className="flex flex-wrap items-center gap-1.5">
      {runId && (
        <Link to={`/runs/${encodeURIComponent(runId)}${scopeProjectId ? `?projectId=${encodeURIComponent(scopeProjectId)}` : ''}`} className="font-mono text-accent hover:underline" aria-label={`Open the run that added ${item.reference || item.itemId}`}>
          {shortRunLabel(runId)}
        </Link>
      )}
      {badge && <span className="rounded-full bg-surface-2 px-2 py-0.5 text-ink-muted">{badge}</span>}
      {!runId && !badge && '—'}
    </span>
  );
}

/**
 * The item table for one work queue.
 * @param queueId The queue whose items are shown.
 * @param onChanged Called after an item is added or re-queued so the parent can refresh the queue's counts.
 * @remarks
 * Steps:
 * 1. Own the page and filters (Status, Batch, Category) in state; changing a filter returns to the first page. The Batch text is applied on Enter or when the box loses focus.
 * 2. Read the page through `useQueueItems`, which polls without touching either value.
 * 3. Render loading, error (403 gets its own wording), empty (filtered or not) or the table; a reference opens that item's detail under its row.
 * 4. Export CSV downloads with the same filters; Re-queue posts then refreshes; the add dialog posts then refreshes.
 * 5. Offer Add item and Re-queue only when the permission matrix allows `queue.addItem` / `queue.requeueItem`.
 */
export function QueueItemsPanel({ queueId, onChanged }: { queueId: string; onChanged?: () => void }) {
  const { queueClient } = useClients();
  const { projectId: scopeProjectId } = useProjectScope();
  // Add item and Re-queue need the queue-management permission (UX only; the Gateway re-checks).
  const canAddItem = useCanDo('queue.addItem');
  const canRequeue = useCanDo('queue.requeueItem');
  const [page, setPage] = useState(0);
  const [pageSize, setPageSize] = useState(QUEUE_ITEMS_PAGE_SIZE);
  const [status, setStatus] = useState<QueueItemStatus | null>(null);
  const [batchDraft, setBatchDraft] = useState('');
  const [batch, setBatch] = useState('');
  const [category, setCategory] = useState<QueueFailureCategory | null>(null);
  const filter = { batchId: batch || null, category };
  const { items, totalCount, isLoading, error, refresh } = useQueueItems(queueId, page, pageSize, status, undefined, filter);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busyItem, setBusyItem] = useState<string | null>(null);
  const [showAdd, setShowAdd] = useState(false);
  const [openItem, setOpenItem] = useState<string | null>(null);
  const filtered = status !== null || batch !== '' || category !== null;

  // The shared Pager is 1-based; this panel keeps its own page in state (several panels can be open, so not the URL).
  const paging = pagingFrom({
    page: page + 1,
    pageSize,
    totalCount,
    setPage: (p) => setPage(p - 1),
    setPageSize: (size) => {
      setPageSize(size);
      setPage(0);
    },
  });

  /** Re-queues one item, then refreshes the list and the parent's counts, success or conflict alike. */
  async function handleRequeue(item: QueueItemSummary) {
    setActionError(null);
    setBusyItem(item.itemId);
    try {
      await queueClient.requeueItem(queueId, item.itemId);
      onChanged?.();
    } catch (e) {
      setActionError(describeFailure(e, 're-queue this item'));
    } finally {
      setBusyItem(null);
      refresh();
    }
  }

  /** Changes the status filter and returns to the first page. */
  function changeStatus(value: string) {
    setStatus(value === '' ? null : (value as QueueItemStatus));
    setPage(0);
  }

  /** Changes the category filter and returns to the first page. */
  function changeCategory(value: string) {
    setCategory(value === '' ? null : (value as QueueFailureCategory));
    setPage(0);
  }

  /** Applies the batch text (Enter or leaving the box) and returns to the first page. */
  function applyBatch(event?: FormEvent) {
    event?.preventDefault();
    const next = batchDraft.trim();
    if (next !== batch) {
      setBatch(next);
      setPage(0);
    }
  }

  return (
    <div className="border-t border-line bg-bg px-4 py-3">
      <Toolbar label="Work queue item controls" className="mb-2 justify-between">
        <ToolbarGroup>
          <label className="text-xs text-ink-muted" htmlFor={`status-${queueId}`}>
            Status
          </label>
          <select id={`status-${queueId}`} className="field-input w-auto py-1 text-xs" value={status ?? ''} onChange={(e) => changeStatus(e.target.value)}>
            <option value="">Any</option>
            {STATUSES.map((s) => (
              <option key={s} value={s}>
                {s}
              </option>
            ))}
          </select>
          <label className="text-xs text-ink-muted" htmlFor={`batch-${queueId}`}>
            Batch
          </label>
          <form onSubmit={applyBatch}>
            <input id={`batch-${queueId}`} className="field-input w-40 py-1 text-xs" value={batchDraft} onChange={(e) => setBatchDraft(e.target.value)} onBlur={() => applyBatch()} placeholder="Batch name" />
          </form>
          <label className="text-xs text-ink-muted" htmlFor={`category-${queueId}`}>
            Category
          </label>
          <select id={`category-${queueId}`} className="field-input w-auto py-1 text-xs" value={category ?? ''} onChange={(e) => changeCategory(e.target.value)}>
            <option value="">Any</option>
            <option value="Business">Business</option>
            <option value="System">System</option>
          </select>
        </ToolbarGroup>
        <ToolbarGroup>
          <QueueExportButton queueId={queueId} status={status} filter={filter} />
          {canAddItem && (
            <Button onClick={() => setShowAdd(true)}>
              <IconPlus size={14} />
              Add item
            </Button>
          )}
        </ToolbarGroup>
      </Toolbar>

      {actionError && (
        <p className="mb-2 text-xs text-danger" role="alert">
          {actionError}
        </p>
      )}

      {isLoading && <p className="py-2 text-xs text-ink-soft">Loading items…</p>}
      {!isLoading && error && (
        <p className="py-2 text-xs text-danger" role="alert">
          {error.status === 403 ? 'You do not have permission to view this work queue’s items.' : error.message}
        </p>
      )}
      {!isLoading && !error && items.length === 0 && (
        <p className="py-2 text-xs text-ink-soft">{status !== null && batch === '' && category === null ? `No ${status} items in this work queue.` : filtered ? 'No items in this work queue match these filters.' : 'No items in this work queue yet.'}</p>
      )}

      {!isLoading && items.length > 0 && (
        <>
          <table className="data-table text-xs">
            <thead>
              <tr className="text-left text-ink-muted">
                <th className="pb-1.5 pr-3 font-medium">Reference</th>
                <th className="pb-1.5 pr-3 font-medium">Status</th>
                <th className="pb-1.5 pr-3 font-medium">Batch</th>
                <th className="pb-1.5 pr-3 font-medium">Added by</th>
                <th className="pb-1.5 pr-3 font-medium">Result</th>
                <th className="pb-1.5 pr-3 font-medium">Updated</th>
                <th className="pb-1.5 font-medium">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => {
                const requeueable = item.statusName === 'Failed' || item.statusName === 'Abandoned';
                const open = openItem === item.itemId;
                const label = item.reference || item.itemId;
                return (
                  <ItemRows key={item.itemId} open={open}>
                    <tr className="border-t border-line/60 align-top" data-testid={`item-row-${item.itemId}`}>
                      <td className="py-1.5 pr-3 font-mono">
                        <button type="button" className="text-left text-accent hover:underline" aria-expanded={open} aria-label={`${open ? 'Hide' : 'Show'} details of ${label}`} onClick={() => setOpenItem(open ? null : item.itemId)}>
                          {item.reference || '—'}
                        </button>
                      </td>
                      <td className="py-1.5 pr-3">
                        <span className={`inline-flex rounded-sm px-1.5 py-0.5 font-medium ${STATUS_TONE[item.statusName]}`}>{item.statusName}</span>
                      </td>
                      <td className="py-1.5 pr-3 text-ink-soft">{item.batchId || item.inputMetadata?.batch || '—'}</td>
                      <td className="py-1.5 pr-3 text-ink-soft" data-testid={`item-added-by-${item.itemId}`}>
                        <AddedByCell item={item} scopeProjectId={scopeProjectId} />
                      </td>
                      <td className="max-w-sm break-words py-1.5 pr-3 text-ink-soft" data-testid={`item-result-${item.itemId}`}>
                        <QueueResultCell item={item} />
                        {item.statusName === 'Failed' && !item.category && item.exceptionMessage && (
                          <div>
                            <ItemErrorText text={item.exceptionMessage} />
                          </div>
                        )}
                      </td>
                      <td className="py-1.5 pr-3 text-ink-soft">{updatedText(item)}</td>
                      <td className="py-1.5">
                        {requeueable && canRequeue && (
                          <Button size="sm" disabled={busyItem === item.itemId} aria-label={`Re-queue ${label}`} onClick={() => void handleRequeue(item)}>
                            {busyItem === item.itemId ? 'Re-queuing…' : 'Re-queue'}
                          </Button>
                        )}
                      </td>
                    </tr>
                    {open && (
                      <tr className="border-t border-line/60 bg-surface">
                        <td colSpan={7} className="px-3 py-3">
                          <QueueItemDetail queueId={queueId} itemId={item.itemId} />
                        </td>
                      </tr>
                    )}
                  </ItemRows>
                );
              })}
            </tbody>
          </table>
          <Pager paging={paging} label="Item pages" />
        </>
      )}

      {showAdd && (
        <AddItemDialog
          queueId={queueId}
          onClose={() => setShowAdd(false)}
          onAdded={() => {
            setShowAdd(false);
            onChanged?.();
            refresh();
          }}
        />
      )}
    </div>
  );
}

/** Groups an item's row and its optional detail row under one key (a fragment). */
function ItemRows({ children }: { children: React.ReactNode; open: boolean }) {
  return <>{children}</>;
}

/**
 * The add-item dialog: content JSON, optional reference, priority.
 * @param queueId The queue to add to.
 * @param onClose Closes without adding.
 * @param onAdded Called after the server accepted the item.
 * @remarks
 * Steps: 1. Validate the content is JSON before sending anything. 2. Call `addItem` with the content
 * string, the trimmed reference (null when blank) and the priority. 3. Show 403/other failures in the
 * dialog and keep it open so nothing typed is lost.
 */
function AddItemDialog({ queueId, onClose, onAdded }: { queueId: string; onClose(): void; onAdded(): void }) {
  const { queueClient } = useClients();
  const [content, setContent] = useState('{}');
  const [reference, setReference] = useState('');
  const [priority, setPriority] = useState('0');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  /** Validates, then submits. */
  async function submit() {
    setFormError(null);
    try {
      JSON.parse(content);
    } catch {
      setFormError('Content must be valid JSON.');
      return;
    }
    setSubmitting(true);
    try {
      await queueClient.addItem(queueId, content, reference.trim() || null, Number(priority) || 0);
      onAdded();
    } catch (e) {
      setFormError(describeFailure(e, 'add items to this work queue'));
      setSubmitting(false);
    }
  }

  return (
    <Dialog title="Add item" onClose={onClose}>
      <div className="flex flex-col gap-3">
        <div>
          <label className="field-label" htmlFor="item-content">
            Content (JSON)
          </label>
          <textarea id="item-content" className="field-input font-mono" rows={5} value={content} onChange={(e) => setContent(e.target.value)} autoFocus />
        </div>
        <div>
          <label className="field-label" htmlFor="item-reference">
            Reference (optional; a repeated reference is not added twice)
          </label>
          <input id="item-reference" className="field-input" value={reference} onChange={(e) => setReference(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor="item-priority">
            Priority
          </label>
          <input id="item-priority" type="number" className="field-input" value={priority} onChange={(e) => setPriority(e.target.value)} />
        </div>
        {formError && (
          <p className="text-sm text-danger" role="alert">
            {formError}
          </p>
        )}
        <div className="flex justify-end gap-2 pt-1">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={submitting} onClick={() => void submit()}>
            {submitting ? 'Adding…' : 'Add item'}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
