/**
 * File: useDashboardDaily.ts
 * One hook, one concern: loads the daily run outcomes and LLM cost for the Dashboard's two trend charts, for 7 or 30 days and the
 * selected project. It fails on its own (an error becomes `error`; the key figures and lists keep working) and ignores a late
 * answer after the inputs change. Mirrors `useDashboardSummary`'s refresh-token shape.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { DashboardDay } from '@/shared/api/IDashboardClient';

/** What {@link useDashboardDaily} returns. */
export interface UseDashboardDailyResult {
  /** One entry per UTC day, oldest first; empty while loading or after a failure. */
  readonly days: readonly DashboardDay[];
  readonly isLoading: boolean;
  readonly error: ApiError | null;
}

/**
 * Loads the trend data.
 * @param days The period in days (7 or 30).
 * @param projectId The selected project, or null for all.
 * @param refreshToken Changing it reloads (the page's Refresh button).
 * @returns The days, loading flag and error.
 * @remarks Steps: mark loading and clear the error; call `getDaily(days, projectId)` (a client without it counts as a failure); store the days or an ApiError; ignore a stale answer.
 */
export function useDashboardDaily(days: 7 | 30, projectId: string | null, refreshToken: number): UseDashboardDailyResult {
  const { dashboardClient } = useClients();
  const [state, setState] = useState<UseDashboardDailyResult>({ days: [], isLoading: true, error: null });

  useEffect(() => {
    let cancelled = false;
    setState({ days: [], isLoading: true, error: null });
    Promise.resolve()
      .then(() => dashboardClient.getDaily(days, projectId))
      .then((result) => !cancelled && setState({ days: result.days, isLoading: false, error: null }))
      .catch((err: unknown) => !cancelled && setState({ days: [], isLoading: false, error: err instanceof ApiError ? err : new ApiError('Failed to load the trend charts.', null, 'unknown') }));
    return () => {
      cancelled = true;
    };
  }, [dashboardClient, days, projectId, refreshToken]);

  return state;
}
