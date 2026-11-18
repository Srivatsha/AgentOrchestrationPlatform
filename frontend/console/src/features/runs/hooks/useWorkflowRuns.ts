/**
 * File: useWorkflowRuns.ts
 * One hook, one concern (SRP): fetches pages of run summaries for one filter. Filtering and paging
 * are both server-side: a changed filter starts again from the first page, and "load more" asks the
 * server for the next page by its `nextCursor`. Nothing is merged across projects on the client.
 * Does not own auth-token refresh or approval-resolution logic -- those are `useAuth`/`useResolveApproval`'s jobs.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunListFilter, RunSummary } from '@/shared/api/types';

/** The state `useWorkflowRuns` exposes to a run-list view. */
export interface UseWorkflowRunsResult {
  runs: RunSummary[];
  /** True while the first page of the current filter is loading. */
  isLoading: boolean;
  /** True while a following page is loading. */
  isLoadingMore: boolean;
  error: ApiError | null;
  /** Whether the server has another page after the ones loaded. */
  hasMore: boolean;
  /** Appends the next page (no-op when there is none or one is already loading). */
  loadMore(): void;
  /** Reloads from the first page with the same filter. */
  refresh(): void;
}

/** Turns anything thrown into the `ApiError` a view renders. */
function toApiError(err: unknown, fallback: string): ApiError {
  return err instanceof ApiError ? err : new ApiError(fallback, null, 'unknown');
}

/**
 * Loads run summaries page by page for `filter`.
 * @param pageSize How many runs to request per page.
 * @param filter Server-side filters; a new filter value (compared by content) restarts from page one.
 * @param enabled When false nothing is requested (e.g. the filter is invalid) and the list is empty.
 * @returns The runs loaded so far, loading/error state, and `loadMore`/`refresh` triggers.
 * @remarks
 * Steps:
 * 1. On mount, a filter change, or `refresh`, request page one (no cursor) and replace the list.
 * 2. `loadMore` requests the page after `nextCursor` with the SAME filter and appends it.
 * 3. A reply that arrives after the filter changed is discarded.
 */
export function useWorkflowRuns(pageSize = 50, filter: RunListFilter = {}, enabled = true): UseWorkflowRunsResult {
  const { workflowRunReadClient } = useClients();
  const [runs, setRuns] = useState<RunSummary[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [isLoadingMore, setIsLoadingMore] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  // Compare the filter by content so a fresh-but-equal object does not refetch.
  const filterKey = JSON.stringify([filter.projectId ?? null, filter.status ?? null, filter.workflowId ?? null, filter.from ?? null, filter.to ?? null]);
  const filterRef = useRef(filter);
  filterRef.current = filter;
  const generationRef = useRef(0);

  useEffect(() => {
    const generation = ++generationRef.current;
    if (!enabled) {
      setRuns([]);
      setNextCursor(null);
      setError(null);
      setIsLoading(false);
      return;
    }
    setIsLoading(true);
    setIsLoadingMore(false);
    setError(null);

    workflowRunReadClient
      .listRuns(null, pageSize, filterRef.current)
      .then((page) => {
        if (generation !== generationRef.current) return;
        setRuns(page.items);
        setNextCursor(page.nextCursor);
      })
      .catch((err: unknown) => {
        if (generation !== generationRef.current) return;
        setRuns([]);
        setNextCursor(null);
        setError(toApiError(err, 'Failed to load runs.'));
      })
      .finally(() => {
        if (generation === generationRef.current) setIsLoading(false);
      });
  }, [workflowRunReadClient, pageSize, filterKey, refreshToken, enabled]);

  const loadMore = useCallback(() => {
    if (!nextCursor || isLoadingMore || isLoading) return;
    const generation = generationRef.current;
    setIsLoadingMore(true);
    workflowRunReadClient
      .listRuns(nextCursor, pageSize, filterRef.current)
      .then((page) => {
        if (generation !== generationRef.current) return;
        setRuns((prev) => [...prev, ...page.items]);
        setNextCursor(page.nextCursor);
      })
      .catch((err: unknown) => {
        if (generation !== generationRef.current) return;
        setError(toApiError(err, 'Failed to load more runs.'));
      })
      .finally(() => {
        if (generation === generationRef.current) setIsLoadingMore(false);
      });
  }, [workflowRunReadClient, pageSize, nextCursor, isLoadingMore, isLoading]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { runs, isLoading, isLoadingMore, error, hasMore: nextCursor !== null, loadMore, refresh };
}
