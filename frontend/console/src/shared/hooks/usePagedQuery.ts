/**
 * File: usePagedQuery.ts
 * One hook, one concern (SRP): loads ONE server page of a list at a time (build-console-pagination). The page and page
 * size live in the URL through `useServerPaging`; every change of page, page size, filter key or refresh requests exactly that
 * page (`page` and `pageSize` are passed to the fetch function), and the returned `totalCount` feeds the shared Pager. A filter
 * change (the `resetKey`) returns to page 1 before anything is fetched, so a stale page number is never sent with a new filter.
 * Failures become an `ApiError` so views can tell a 403 from a generic error.
 */
import { useCallback, useEffect, useRef, useState, type Dispatch, type SetStateAction } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { PageEnvelope } from '@/shared/api/httpClient';
import { useServerPaging, type Paging, type UsePagingOptions } from '@/shared/ui/Pager';

/** The rows of one page and the total across all pages. */
export type PageResult<T> = Pick<PageEnvelope<T>, 'items' | 'totalCount'>;

/** What {@link usePagedQuery} returns. */
export interface UsePagedQueryResult<T> {
  /** The rows of the current page (empty while the first load runs). */
  items: T[];
  /** Rows across all pages, as the server counted them (after its filters). */
  totalCount: number;
  /** The state a `<Pager paging={...} />` renders and controls. */
  paging: Paging;
  isLoading: boolean;
  error: ApiError | null;
  /** Requests the current page again. */
  refresh(): void;
  /** Lets a caller update the loaded rows in place (an optimistic change) without a refetch. */
  setItems: Dispatch<SetStateAction<T[]>>;
}

/** Options of {@link usePagedQuery}. */
export interface UsePagedQueryOptions extends UsePagingOptions {
  /** When false nothing is requested and the list stays empty (a view that is not open, or a caller without access). */
  enabled?: boolean;
  /** Message of the generic `ApiError` made from a non-API failure. */
  failureMessage: string;
}

/**
 * Loads one server page of a list.
 * @param fetchPage Requests a page; it must send `page` and `pageSize` to the server and return `{ items, totalCount }`.
 * @param deps Everything else the request depends on (clients, filters). Include the clients and every filter value.
 * @param options Paging URL options, `enabled`, and the failure message.
 * @returns The page rows, the total, the Pager state, loading and error state, `refresh` and `setItems`.
 * @remarks
 * Steps:
 * 1. Read the requested page and size from the URL (`useServerPaging`); `resetKey` sends the list back to page 1.
 * 2. When enabled, mark loading and call `fetchPage(page, pageSize)`; store the rows and total, or the ApiError.
 * 3. If the filter key just changed and the URL still names a later page, skip this request: the reset to page 1 is in
 *    flight and the next render requests page 1.
 * 4. Ignore a response that arrives after a newer request or unmount.
 * 5. If the server answers an empty page past the end (the list shrank), move to the last available page.
 */
export function usePagedQuery<T>(fetchPage: (page: number, pageSize: number) => Promise<PageResult<T>>, deps: readonly unknown[], options: UsePagedQueryOptions): UsePagedQueryResult<T> {
  const { enabled = true, failureMessage, ...pagingOptions } = options;
  const server = useServerPaging(pagingOptions);
  const [items, setItems] = useState<T[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [isLoading, setIsLoading] = useState(enabled);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  const fetchRef = useRef(fetchPage);
  fetchRef.current = fetchPage;
  const seenKey = useRef(pagingOptions.resetKey);

  const { page, pageSize } = server;
  useEffect(() => {
    if (!enabled) {
      setIsLoading(false);
      return;
    }
    if (seenKey.current !== pagingOptions.resetKey) {
      seenKey.current = pagingOptions.resetKey;
      if (page !== 1) return;
    }
    let cancelled = false;
    setIsLoading(true);
    setError(null);
    fetchRef
      .current(page, pageSize)
      .then((result) => {
        if (cancelled) return;
        setItems(result.items);
        setTotalCount(result.totalCount);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError(failureMessage, null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [enabled, page, pageSize, refreshToken, pagingOptions.resetKey, ...deps]);

  const paging = server.paging(totalCount);
  const pastEnd = !isLoading && !error && items.length === 0 && totalCount > 0 && page > paging.pageCount;
  const lastPage = paging.pageCount;
  const setPage = paging.setPage;
  useEffect(() => {
    if (pastEnd) setPage(lastPage);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pastEnd, lastPage]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);
  return { items, totalCount, paging, isLoading, error, refresh, setItems };
}
