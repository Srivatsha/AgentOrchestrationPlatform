/**
 * File: useFailedRuns24h.ts
 * One hook, one concern: the number of runs that failed in the last 24 hours, for the Dashboard's "Failed runs (24 h)" tile. It
 * asks the existing dashboard summary for a one-day window (`windowDays = 1`, which is 24 hours) for the selected project, so the
 * figure does not move with the page's period picker. It fails on its own: an error leaves the count null and the tile shows a dash.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';

/** What {@link useFailedRuns24h} returns. */
export interface FailedRuns24h {
  /** Runs that failed in the last 24 hours, or null while loading or when the call failed. */
  readonly count: number | null;
  /** True when the call failed (the tile shows a dash, not zero). */
  readonly failed: boolean;
}

/**
 * Loads the 24-hour failed-run count.
 * @param projectId The selected project, or null for all projects.
 * @param refreshToken Changing it reloads (the page's Refresh button).
 * @returns The count and a failure flag.
 * @remarks Steps: reset to loading; call `getSummary(1, projectId)`; keep `runs.failed`, or flag a failure; ignore a late answer.
 */
export function useFailedRuns24h(projectId: string | null, refreshToken: number): FailedRuns24h {
  const { dashboardClient } = useClients();
  const [state, setState] = useState<FailedRuns24h>({ count: null, failed: false });

  useEffect(() => {
    let cancelled = false;
    setState({ count: null, failed: false });
    dashboardClient
      .getSummary(1, projectId)
      .then((s) => !cancelled && setState({ count: s.runs.failed, failed: false }))
      .catch(() => !cancelled && setState({ count: null, failed: true }));
    return () => {
      cancelled = true;
    };
  }, [dashboardClient, projectId, refreshToken]);

  return state;
}
