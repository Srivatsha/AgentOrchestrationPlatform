/**
 * File: useDashboardSummary.ts
 * One hook, one concern (SRP): fetches the Dashboard's summary. Mirrors `useWorkflowRuns.ts`'s
 * own `refreshToken`-driven loading/error/refresh shape exactly, so every list-style hook in this
 * app behaves identically from a component's point of view.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { DashboardSummary } from '@/shared/api/IDashboardClient';

/** The state `useDashboardSummary` exposes to the Dashboard page. */
export interface UseDashboardSummaryResult {
  summary: DashboardSummary | null;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/** Loads the Dashboard summary for the current tenant over the given window; refetches when the window or project changes.
 * @param windowDays How many days back the window covers.
 * @param projectId Optional project that scopes the runs family only. */
export function useDashboardSummary(windowDays: number, projectId: string | null = null): UseDashboardSummaryResult {
  const { dashboardClient } = useClients();
  const [summary, setSummary] = useState<DashboardSummary | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);
    setSummary(null);

    dashboardClient
      .getSummary(windowDays, projectId)
      .then((result) => {
        if (!cancelled) {
          setSummary(result);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setError(err instanceof ApiError ? err : new ApiError('Failed to load dashboard.', null, 'unknown'));
        }
      })
      .finally(() => {
        if (!cancelled) {
          setIsLoading(false);
        }
      });

    return () => {
      cancelled = true;
    };
  }, [dashboardClient, windowDays, projectId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { summary, isLoading, error, refresh };
}
