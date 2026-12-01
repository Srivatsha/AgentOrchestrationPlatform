/**
 * File: useWorkflowRuns.ts
 * One hook, one concern (SRP): fetches ONE page of run summaries for one filter, for the shared Pager. Filtering and paging are both
 * server-side: the page and page size live in the URL (`useServerPaging`), a changed filter returns to page 1 before anything is
 * fetched, and every change asks the Gateway for exactly that page. The Gateway's run list is cursor-paged with no total: its cursor
 * is the row offset (see `RunsController.ListRuns`: "Opaque offset cursor"), so page N is requested with cursor `(N-1) * pageSize` and the
 * answer's `nextCursor` says whether a following page exists. The hook turns that into the Pager's state (`hasMore`: the bar says "more
 * available" and has no Last button). Nothing is merged across projects on the client.
 * Does not own auth-token refresh or approval-resolution logic -- those are `useAuth`/`useResolveApproval`'s jobs.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunListFilter, RunSummary } from '@/shared/api/types';
import { useServerPaging, type Paging } from '@/shared/ui/Pager';

/** The state `useWorkflowRuns` exposes to a run-list view. */
export interface UseWorkflowRunsResult {
  /** The runs of the current page. */
  runs: RunSummary[];
  /** True while the current page is loading. */
  isLoading: boolean;
  error: ApiError | null;
  /** The state the shared Pager renders and controls. */
  paging: Paging;
  /** Reloads the current page with the same filter. */
  refresh(): void;
}

/** Turns anything thrown into the `ApiError` a view renders. */
function toApiError(err: unknown, fallback: string): ApiError {
  return err instanceof ApiError ? err : new ApiError(fallback, null, 'unknown');
}

/**
 * Loads one page of run summaries for `filter`.
 * @param defaultPageSize Rows per page when the URL names none.
 * @param filter Server-side filters; a new filter value (compared by content) returns to page 1.
 * @param enabled When false nothing is requested (e.g. the filter is invalid) and the list is empty.
 * @returns The page's runs, loading/error state, the Pager state and `refresh`.
 * @remarks
 * Steps:
 * 1. Read the page and size from the URL; the filter key is the paging reset key, so a filter change drops the page parameter.
 * 2. If the filter just changed and the URL still names a later page, skip: the reset to page 1 is in flight.
 * 3. Request page N with the offset cursor `(N-1) * pageSize` (none for page 1) and store its rows and whether more exist.
 * 4. A reply that arrives after the inputs changed is discarded; an empty page past the end steps back one page.
 * 5. Build the Pager state: rows known so far are `offset + rows`; when a next page exists the page counts as full, plus one row.
 */
export function useWorkflowRuns(defaultPageSize = 50, filter: RunListFilter = {}, enabled = true): UseWorkflowRunsResult {
  const { workflowRunReadClient } = useClients();
  const filterKey = JSON.stringify([filter.projectId ?? null, filter.status ?? null, filter.workflowId ?? null, filter.from ?? null, filter.to ?? null, filter.startedByKind ?? null]);
  const server = useServerPaging({ resetKey: filterKey, defaultPageSize });
  const [runs, setRuns] = useState<RunSummary[]>([]);
  const [hasMore, setHasMore] = useState(false);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  const filterRef = useRef(filter);
  filterRef.current = filter;
  const serverRef = useRef(server);
  serverRef.current = server;
  const generationRef = useRef(0);
  const appliedKeyRef = useRef(filterKey);
  const { page, pageSize } = server;

  useEffect(() => {
    const generation = ++generationRef.current;
    if (!enabled) {
      setRuns([]);
      setHasMore(false);
      setError(null);
      setIsLoading(false);
      return;
    }
    // A filter change while the URL still holds a later page: the reset to page 1 is in flight, so wait for it.
    const filterChanged = appliedKeyRef.current !== filterKey;
    appliedKeyRef.current = filterKey;
    if (filterChanged && page > 1) return;

    setIsLoading(true);
    setError(null);
    const cursor = page > 1 ? String((page - 1) * pageSize) : null;
    workflowRunReadClient
      .listRuns(cursor, pageSize, filterRef.current)
      .then((result) => {
        if (generation !== generationRef.current) return;
        setRuns(result.items);
        setHasMore(result.nextCursor !== null);
        if (result.items.length === 0 && page > 1) serverRef.current.paging((page - 1) * pageSize).setPage(page - 1);
      })
      .catch((err: unknown) => {
        if (generation !== generationRef.current) return;
        setRuns([]);
        setHasMore(false);
        setError(toApiError(err, 'Failed to load runs.'));
      })
      .finally(() => {
        if (generation === generationRef.current) setIsLoading(false);
      });
  }, [workflowRunReadClient, page, pageSize, filterKey, refreshToken, enabled]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);
  const offset = (page - 1) * pageSize;
  // With a next page known to exist this page counts as full, so the Pager has a following page to offer.
  const known = hasMore ? Math.max(offset + runs.length, page * pageSize) + 1 : offset + runs.length;
  const paging = server.paging(known, { hasMore });

  return { runs, isLoading, error, paging, refresh };
}
