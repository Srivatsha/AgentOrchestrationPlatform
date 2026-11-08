/**
 * File: QueuesPage.tsx
 * The Queues module: list/create queues, expand a row to see its items, add an item -- against
 * the real build-queues-service (Tier 4) endpoints, including the real claim-race fix proven in
 * `EfQueueConsumer.cs`.
 *
 * Added 2026-10-30 (flat project scoping): takes an optional `projectId` prop, same precedent as
 * AssetsPage.tsx - the standalone `/queues` route renders this unfiltered; a Project's own Queues
 * tab renders it scoped to that project, for both listing and new-queue creation.
 *
 * Updated 2026-11-08 (build-queue-operations): shows the abandoned count and refreshes the counts after an
 * item is added or re-queued in the expanded panel.
 */
import { useState } from 'react';
import { useQueues } from '../hooks/useQueues';
import { useClients } from '../clients/ClientProvider';
import { Dialog } from '../components/Dialog';
import { QueueItemsPanel } from '../components/QueueItemsPanel';
import { IconChevronDown, IconChevronRight, IconPlus, IconQueues } from '../components/icons';
import { ApiError } from '../api/errors';

/**
 * The Queues module page.
 * @param projectId Optional project scope; null lists every queue and creates unscoped queues.
 * @remarks
 * Steps:
 * 1. Load the queue list (scoped when `projectId` is set) with its counts.
 * 2. Render one expandable row per queue; the open row shows its items panel, which refreshes the counts on change.
 * 3. A "New queue" dialog creates a queue through `handleCreate`.
 */
export function QueuesPage({ projectId = null }: { projectId?: string | null } = {}) {
  const { queues, isLoading, error, refresh } = useQueues(projectId);
  const { queueClient } = useClients();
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
      <div className="flex items-center justify-between">
        <div>
          <h1 className="font-display text-xl font-semibold text-ink">Queues</h1>
          <p className="text-sm text-ink-soft">Transactional work-item queues for high-volume automation.</p>
        </div>
        <button type="button" onClick={() => setShowCreate(true)} className="btn-primary">
          <IconPlus size={16} />
          New queue
        </button>
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading queues…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && queues.length === 0 && (
        <div className="card flex flex-col items-center gap-2 py-10 text-center">
          <IconQueues size={28} className="text-ink-muted" />
          <p className="text-sm text-ink-soft">No queues yet. Create one to start distributing work items.</p>
        </div>
      )}

      {queues.length > 0 && (
        <div className="flex flex-col gap-2">
          {queues.map((q) => {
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

      {showCreate && (
        <Dialog title="New queue" onClose={() => setShowCreate(false)}>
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
              <button type="button" className="btn-secondary" onClick={() => setShowCreate(false)}>
                Cancel
              </button>
              <button type="button" className="btn-primary" disabled={!name.trim() || submitting} onClick={handleCreate}>
                {submitting ? 'Creating…' : 'Create queue'}
              </button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
