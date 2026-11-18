/**
 * File: useReleaseOverview.ts
 * One hook, one concern (SRP): fetches pages of the release overview for one project filter. Filtering
 * and paging are server-side: a changed project restarts from page one, and "load more" asks for the
 * next page by `nextCursor`. The environment columns come from the response, so the list of
 * environments is whatever the server says (never hard-coded here).
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ReleaseOverviewItemDto } from './api/releaseOverviewClient';

/** What `useReleaseOverview` exposes to the Environments page. */
export interface UseReleaseOverviewResult {
  /** Environment codes in render order (from the first page; empty until loaded). */
  environments: string[];
  items: ReleaseOverviewItemDto[];
  /** True while the first page of the current filter is loading. */
  isLoading: boolean;
  isLoadingMore: boolean;
  error: ApiError | null;
  hasMore: boolean;
  /** Appends the next page (no-op when there is none or one is loading). */
  loadMore(): void;
  /** Reloads from the first page. */
  refresh(): void;
}

/** Turns anything thrown into the `ApiError` a view renders. */
function toApiError(err: unknown, fallback: string): ApiError {
  return err instanceof ApiError ? err : new ApiError(fallback, null, 'unknown');
}

/**
 * Loads the release overview page by page.
 * @param pageSize Rows requested per page.
 * @param projectId Restrict to one project; null = all projects.
 * @returns Rows loaded so far, environments, loading/error state, and `loadMore`/`refresh`.
 * @remarks
 * Steps:
 * 1. On mount, a project change, or `refresh`, request page one and replace the list.
 * 2. `loadMore` requests the page after `nextCursor` with the same project and appends it.
 * 3. A reply that arrives after the filter changed is discarded.
 */
export function useReleaseOverview(pageSize: number, projectId: string | null): UseReleaseOverviewResult {
  const { releaseOverviewClient } = useClients();
  const [environments, setEnvironments] = useState<string[]>([]);
  const [items, setItems] = useState<ReleaseOverviewItemDto[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [isLoadingMore, setIsLoadingMore] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  const generationRef = useRef(0);

  useEffect(() => {
    const generation = ++generationRef.current;
    setIsLoading(true);
    setIsLoadingMore(false);
    setError(null);
    releaseOverviewClient
      .getOverview({ projectId, pageSize })
      .then((page) => {
        if (generation !== generationRef.current) return;
        setEnvironments(page.environments);
        setItems(page.items);
        setNextCursor(page.nextCursor);
      })
      .catch((err: unknown) => {
        if (generation !== generationRef.current) return;
        setItems([]);
        setNextCursor(null);
        setError(toApiError(err, 'Failed to load the release overview.'));
      })
      .finally(() => {
        if (generation === generationRef.current) setIsLoading(false);
      });
  }, [releaseOverviewClient, pageSize, projectId, refreshToken]);

  const loadMore = useCallback(() => {
    if (!nextCursor || isLoadingMore || isLoading) return;
    const generation = generationRef.current;
    setIsLoadingMore(true);
    releaseOverviewClient
      .getOverview({ projectId, pageSize, cursor: nextCursor })
      .then((page) => {
        if (generation !== generationRef.current) return;
        setItems((prev) => [...prev, ...page.items]);
        setNextCursor(page.nextCursor);
      })
      .catch((err: unknown) => {
        if (generation !== generationRef.current) return;
        setError(toApiError(err, 'Failed to load more workflows.'));
      })
      .finally(() => {
        if (generation === generationRef.current) setIsLoadingMore(false);
      });
  }, [releaseOverviewClient, projectId, pageSize, nextCursor, isLoadingMore, isLoading]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { environments, items, isLoading, isLoadingMore, error, hasMore: nextCursor !== null, loadMore, refresh };
}
