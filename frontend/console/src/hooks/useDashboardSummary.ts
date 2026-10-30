/**
 * File: useDashboardSummary.ts
 * One hook, one concern (SRP): fetches the Dashboard's summary. Mirrors `useWorkflowRuns.ts`'s
 * own `refreshToken`-driven loading/error/refresh shape exactly, so every list-style hook in this
 * app behaves identically from a component's point of view.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { DashboardSummary } from '../api/IDashboardClient';

/** The state `useDashboardSummary` exposes to the Dashboard page. */
export interface UseDashboardSummaryResult {
  summary: DashboardSummary | null;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/** Loads the Dashboard summary for the current tenant over the given window.
 * @param windowDays How many days back the window covers. */
export function useDashboardSummary(windowDays: number): UseDashboardSummaryResult {
  const { dashboardClient } = useClients();
  const [summary, setSummary] = useState<DashboardSummary | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    dashboardClient
      .getSummary(windowDays)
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
  }, [dashboardClient, windowDays, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { summary, isLoading, error, refresh };
}
