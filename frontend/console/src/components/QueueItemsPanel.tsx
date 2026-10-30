/**
 * File: QueueItemsPanel.tsx
 * The expanded, in-place item list for one queue row on `QueuesPage` -- fetched on demand (only
 * when a queue is expanded), not pre-fetched for every queue on the page.
 */
import { useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { QueueItemSummary } from '../api/IQueueClient';

const STATUS_TONE: Record<QueueItemSummary['statusName'], string> = {
  New: 'bg-accent-tint text-accent',
  InProgress: 'bg-warning-tint text-warning',
  Successful: 'bg-success-tint text-success',
  Failed: 'bg-danger-tint text-danger',
  Abandoned: 'bg-surface-2 text-ink-muted',
};

export function QueueItemsPanel({ queueId }: { queueId: string }) {
  const { queueClient } = useClients();
  const [items, setItems] = useState<QueueItemSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);

  useEffect(() => {
    let cancelled = false;
    queueClient
      .listItems(queueId, 0, 25)
      .then((result) => {
        if (!cancelled) setItems(result);
      })
      .catch((e: unknown) => {
        if (!cancelled) setError(e instanceof ApiError ? e : new ApiError('Failed to load items.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [queueClient, queueId]);

  if (isLoading) return <p className="px-4 py-3 text-xs text-ink-soft">Loading items…</p>;
  if (error)
    return (
      <p className="px-4 py-3 text-xs text-danger" role="alert">
        {error.message}
      </p>
    );
  if (items.length === 0) return <p className="px-4 py-3 text-xs text-ink-soft">No items in this queue yet.</p>;

  return (
    <div className="border-t border-line bg-bg px-4 py-3">
      <table className="w-full text-xs">
        <thead>
          <tr className="text-left text-ink-muted">
            <th className="pb-1.5 pr-3 font-medium">Status</th>
            <th className="pb-1.5 pr-3 font-medium">Reference</th>
            <th className="pb-1.5 pr-3 font-medium">Priority</th>
            <th className="pb-1.5 pr-3 font-medium">Retries</th>
            <th className="pb-1.5 font-medium">Created</th>
          </tr>
        </thead>
        <tbody>
          {items.map((item) => (
            <tr key={item.itemId} className="border-t border-line/60">
              <td className="py-1.5 pr-3">
                <span className={`inline-flex rounded-sm px-1.5 py-0.5 font-medium ${STATUS_TONE[item.statusName]}`}>
                  {item.statusName}
                </span>
              </td>
              <td className="py-1.5 pr-3 font-mono text-ink-soft">{item.reference || '—'}</td>
              <td className="py-1.5 pr-3 text-ink-soft">{item.priority}</td>
              <td className="py-1.5 pr-3 text-ink-soft">{item.retryCount}</td>
              <td className="py-1.5 text-ink-soft">{new Date(item.createdAt).toLocaleString()}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
