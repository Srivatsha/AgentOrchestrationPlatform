/**
 * File: QueueItemsPanel.tsx
 * The expanded, in-place item list for one queue row on `QueuesPage` -- fetched on demand (only
 * when a queue is expanded), not pre-fetched for every queue on the page.
 *
 * Updated 2026-11-08 (build-queue-operations): server paging and a status filter, per-item last error /
 * start / end / retry count (the item's current RetryCount and last ExceptionMessage only -- there is no
 * per-attempt history), a re-queue action for Failed or Abandoned items, an add-item dialog, and live
 * reconciliation by item that never resets the page or filter (see `useQueueItems`).
 *
 * Updated 2026-11-20 (build-queue-consumer): a Run column (link to the item's most recent run, keeping the project scope
 * in the URL, plus the number of runs started) and a last error that is plain text, truncated with an expand control.
 *
 * Updated 2026-11-08 (build-console-design-system): the filter row is a shared `Toolbar`, buttons use the
 * shared `Button`, and Add item and Re-queue are offered only to people holding the queue-management permission
 * (UX only: the Gateway still decides).
 */
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { useClients } from '@/shared/api/ClientProvider';
import { useQueueItems } from '../hooks/useQueueItems';
import { ApiError } from '@/shared/api/errors';
import type { QueueItemStatus, QueueItemSummary } from '@/shared/api/IQueueClient';
import { Dialog } from '@/shared/ui/Dialog';
import { IconPlus } from '@/shared/ui/icons';
import { Button, Pager, Toolbar, ToolbarGroup, pagingFrom } from '@/shared/ui';
import { ACTION_PERMISSIONS, useCanDo } from '@/features/auth/permissionMatrix';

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

/** Longest error shown before the text is cut and an expand control appears. */
export const ERROR_PREVIEW_CHARS = 120;

/**
 * A queue item's last error as plain text. React renders the string as text (never HTML); a long one is cut with
 * an ellipsis, the full text is the tooltip, and "Show more" / "Show less" expands it in place.
 * @param text The error message, or null/empty for none.
 */
export function ItemErrorText({ text }: { text: string | null }) {
  const [expanded, setExpanded] = useState(false);
  if (!text) return <>—</>;
  const long = text.length > ERROR_PREVIEW_CHARS;
  return (
    <span title={long ? text : undefined} data-testid="item-error">
      {long && !expanded ? `${text.slice(0, ERROR_PREVIEW_CHARS)}…` : text}
      {long && (
        <button type="button" className="ml-1 text-accent hover:underline" aria-expanded={expanded} onClick={() => setExpanded((v) => !v)}>
          {expanded ? 'Show less' : 'Show more'}
        </button>
      )}
    </span>
  );
}

/** Formats an optional timestamp for a table cell. */
function when(value: string | null): string {
  return value ? new Date(value).toLocaleString() : '—';
}

/**
 * The item table for one queue.
 * @param queueId The queue whose items are shown.
 * @param onChanged Called after an item is added or re-queued so the parent can refresh the queue's counts.
 * @remarks
 * Steps:
 * 1. Own the page and filter in state; changing the filter returns to the first page.
 * 2. Read the page through `useQueueItems`, which polls without touching either value.
 * 3. Render loading, error (403 gets its own wording), empty (filtered or not) or the table.
 * 4. Re-queue posts then refreshes; the add dialog posts then refreshes.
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
  const { items, totalCount, isLoading, error, refresh } = useQueueItems(queueId, page, pageSize, status);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busyItem, setBusyItem] = useState<string | null>(null);
  const [showAdd, setShowAdd] = useState(false);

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

  /** Changes the filter and returns to the first page. */
  function changeStatus(value: string) {
    setStatus(value === '' ? null : (value as QueueItemStatus));
    setPage(0);
  }

  return (
    <div className="border-t border-line bg-bg px-4 py-3">
      <Toolbar label="Queue item controls" className="mb-2 justify-between">
        <ToolbarGroup>
          <label className="text-xs text-ink-muted" htmlFor={`status-${queueId}`}>
            Status
          </label>
          <select
            id={`status-${queueId}`}
            className="field-input w-auto py-1 text-xs"
            value={status ?? ''}
            onChange={(e) => changeStatus(e.target.value)}
          >
            <option value="">All</option>
            {STATUSES.map((s) => (
              <option key={s} value={s}>
                {s}
              </option>
            ))}
          </select>
        </ToolbarGroup>
        {canAddItem && (
          <Button onClick={() => setShowAdd(true)}>
            <IconPlus size={14} />
            Add item
          </Button>
        )}
      </Toolbar>

      {actionError && (
        <p className="mb-2 text-xs text-danger" role="alert">
          {actionError}
        </p>
      )}

      {isLoading && <p className="py-2 text-xs text-ink-soft">Loading items…</p>}
      {!isLoading && error && (
        <p className="py-2 text-xs text-danger" role="alert">
          {error.status === 403 ? 'You do not have permission to view this queue’s items.' : error.message}
        </p>
      )}
      {!isLoading && !error && items.length === 0 && (
        <p className="py-2 text-xs text-ink-soft">
          {status ? `No ${status} items in this queue.` : 'No items in this queue yet.'}
        </p>
      )}

      {!isLoading && items.length > 0 && (
        <>
          <table className="data-table text-xs">
            <thead>
              <tr className="text-left text-ink-muted">
                <th className="pb-1.5 pr-3 font-medium">Status</th>
                <th className="pb-1.5 pr-3 font-medium">Reference</th>
                <th className="pb-1.5 pr-3 font-medium">Priority</th>
                <th className="pb-1.5 pr-3 font-medium">Retries</th>
                <th className="pb-1.5 pr-3 font-medium">Run</th>
                <th className="pb-1.5 pr-3 font-medium">Created</th>
                <th className="pb-1.5 pr-3 font-medium">Started</th>
                <th className="pb-1.5 pr-3 font-medium">Ended</th>
                <th className="pb-1.5 pr-3 font-medium">Last error</th>
                <th className="pb-1.5 font-medium">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => {
                const requeueable = item.statusName === 'Failed' || item.statusName === 'Abandoned';
                return (
                  <tr key={item.itemId} className="border-t border-line/60 align-top">
                    <td className="py-1.5 pr-3">
                      <span className={`inline-flex rounded-sm px-1.5 py-0.5 font-medium ${STATUS_TONE[item.statusName]}`}>
                        {item.statusName}
                      </span>
                    </td>
                    <td className="py-1.5 pr-3 font-mono text-ink-soft">{item.reference || '—'}</td>
                    <td className="py-1.5 pr-3 text-ink-soft">{item.priority}</td>
                    <td className="py-1.5 pr-3 text-ink-soft">{item.retryCount}</td>
                    <td className="py-1.5 pr-3 text-ink-soft" data-testid={`item-run-${item.itemId}`}>
                      {item.lastRunId ? (
                        <Link
                          to={`/runs/${encodeURIComponent(item.lastRunId)}${scopeProjectId ? `?projectId=${encodeURIComponent(scopeProjectId)}` : ''}`}
                          className="font-mono text-accent hover:underline"
                          aria-label={`Open the last run of ${item.reference || item.itemId}`}
                        >
                          Open run
                        </Link>
                      ) : (
                        '—'
                      )}
                      {(item.runAttempts ?? 0) > 0 && <span className="ml-1">({item.runAttempts} {item.runAttempts === 1 ? 'attempt' : 'attempts'})</span>}
                    </td>
                    <td className="py-1.5 pr-3 text-ink-soft">{new Date(item.createdAt).toLocaleString()}</td>
                    <td className="py-1.5 pr-3 text-ink-soft">{when(item.startedAt)}</td>
                    <td className="py-1.5 pr-3 text-ink-soft">{when(item.endedAt)}</td>
                    <td className="max-w-xs break-words py-1.5 pr-3 text-ink-soft"><ItemErrorText text={item.exceptionMessage} /></td>
                    <td className="py-1.5">
                      {requeueable && canRequeue && (
                        <Button
                          size="sm"
                          disabled={busyItem === item.itemId}
                          aria-label={`Re-queue ${item.reference || item.itemId}`}
                          onClick={() => void handleRequeue(item)}
                        >
                          {busyItem === item.itemId ? 'Re-queuing…' : 'Re-queue'}
                        </Button>
                      )}
                    </td>
                  </tr>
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
      setFormError(describeFailure(e, 'add items to this queue'));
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
          <textarea
            id="item-content"
            className="field-input font-mono"
            rows={5}
            value={content}
            onChange={(e) => setContent(e.target.value)}
            autoFocus
          />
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
          <input
            id="item-priority"
            type="number"
            className="field-input"
            value={priority}
            onChange={(e) => setPriority(e.target.value)}
          />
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
