/**
 * File: useQueueItems.ts
 * Added 2026-11-08 (build-queue-operations). Loads one page of a queue's items for a given page and
 * status filter and keeps it live by polling. Polling is reconciled by item (merged by `itemId`), never a
 * wipe-and-replace, and it never changes the caller's page or filter. It pauses while the tab is hidden
 * and catches up once when the tab becomes visible again.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { QueueItemFilter, QueueItemStatus, QueueItemSummary } from '@/shared/api/IQueueClient';

/** How often a visible tab re-fetches the current page. */
export const QUEUE_ITEMS_POLL_MS = 5000;

export interface UseQueueItemsResult {
  items: QueueItemSummary[];
  totalCount: number;
  /** True only until the first page for the current page/filter has arrived (or failed). */
  isLoading: boolean;
  /** Set by a failed load; a failed background poll keeps the last good rows and does not set it. */
  error: ApiError | null;
  refresh(): void;
}

/**
 * Merges a freshly fetched page into the current rows by `itemId`.
 * @param prev The rows currently shown.
 * @param next The rows the server just returned, in server order.
 * @returns Rows in server order; an unchanged row keeps its previous object so React skips re-rendering it.
 * @remarks
 * Steps:
 * 1. Index the current rows by `itemId`.
 * 2. For each incoming row, reuse the existing object when every field is equal, else take the incoming one.
 * 3. Return the incoming order, so rows that left the page disappear and new ones appear.
 */
export function mergeItems(prev: QueueItemSummary[], next: QueueItemSummary[]): QueueItemSummary[] {
  const byId = new Map(prev.map((i) => [i.itemId, i]));
  return next.map((incoming) => {
    const existing = byId.get(incoming.itemId);
    // Object members (input metadata, output ...) arrive as new objects on every poll, so they are compared by their JSON.
    const equal = (a: unknown, b: unknown) => a === b || (typeof a === 'object' && typeof b === 'object' && JSON.stringify(a) === JSON.stringify(b));
    const same = existing && (Object.keys(incoming) as (keyof QueueItemSummary)[]).every((k) => equal(existing[k], incoming[k]));
    return same ? existing : incoming;
  });
}

/**
 * Pages, filters and live-reconciles one queue's items.
 * @param queueId The queue.
 * @param page Zero-based page index, owned by the caller.
 * @param pageSize Rows per page.
 * @param status Optional status filter, owned by the caller.
 * @param pollMs Poll interval (overridable for tests).
 * @remarks
 * Steps:
 * 1. On mount and whenever queue/page/filter/refresh changes, fetch the page; keep the old rows visible until
 *    the new page lands. Responses from superseded requests are dropped.
 * 2. Poll on an interval; skip a tick while `document.hidden`; on `visibilitychange` to visible, poll once.
 * 3. A poll result is merged by `itemId`; a poll failure leaves the list as it was.
 */
export function useQueueItems(
  queueId: string,
  page: number,
  pageSize: number,
  status: QueueItemStatus | null,
  pollMs: number = QUEUE_ITEMS_POLL_MS,
  filter?: QueueItemFilter,
): UseQueueItemsResult {
  const batchId = filter?.batchId ?? null;
  const category = filter?.category ?? null;
  const { queueClient } = useClients();
  const [items, setItems] = useState<QueueItemSummary[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  const requestSeq = useRef(0);

  /**
   * Fetches the current page and applies it unless it has been superseded.
   * @param background True for a poll tick: a failure is swallowed instead of surfaced.
   * @param isCancelled Reports whether the owning effect has been torn down.
   * @remarks
   * Steps:
   * 1. Take the next sequence number so any older in-flight request becomes stale.
   * 2. Await the server page; drop the result if the effect was cancelled or a newer request started.
   * 3. Otherwise merge rows, set the total and clear the error (or set the error for a foreground failure).
   * 4. Clear the loading flag only for the latest, still-live request.
   */
  const fetchPage = useCallback(
    async (background: boolean, isCancelled: () => boolean) => {
      const seq = ++requestSeq.current;
      try {
        const result = await (batchId || category ? queueClient.listItems(queueId, page, pageSize, status, { batchId, category }) : queueClient.listItems(queueId, page, pageSize, status));
        if (isCancelled() || seq !== requestSeq.current) return;
        setItems((prev) => mergeItems(prev, result.items));
        setTotalCount(result.totalCount);
        setError(null);
      } catch (e: unknown) {
        if (isCancelled() || seq !== requestSeq.current || background) return;
        setError(e instanceof ApiError ? e : new ApiError('Failed to load items.', null, 'unknown'));
      } finally {
        if (!isCancelled() && seq === requestSeq.current) setIsLoading(false);
      }
    },
    [queueClient, queueId, page, pageSize, status, batchId, category],
  );

  /**
   * Loads the page and keeps it live while the queue/page/filter stays the same.
   * @remarks
   * Steps:
   * 1. Start a foreground fetch for the current inputs.
   * 2. Start an interval whose ticks fetch in the background, skipping ticks while the tab is hidden.
   * 3. Also fetch once when the tab becomes visible again.
   * 4. On cleanup (inputs changed or unmount) mark the effect cancelled so its late responses are ignored,
   *    and remove the timer and listener.
   */
  useEffect(() => {
    let cancelled = false;
    /** Reports whether this effect run has been torn down. */
    const isCancelled = () => cancelled;
    void fetchPage(false, isCancelled);

    /** Background poll: fetch the current page unless the tab is hidden. */
    const tick = () => {
      if (!document.hidden) void fetchPage(true, isCancelled);
    };
    const timer = setInterval(tick, pollMs);
    document.addEventListener('visibilitychange', tick);
    return () => {
      cancelled = true;
      clearInterval(timer);
      document.removeEventListener('visibilitychange', tick);
    };
  }, [fetchPage, pollMs, refreshToken]);

  /** Forces the effect to re-run, giving a fresh foreground fetch of the current page. */
  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { items, totalCount, isLoading, error, refresh };
}
