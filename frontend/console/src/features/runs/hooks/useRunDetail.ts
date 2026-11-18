/**
 * File: useRunDetail.ts
 * One hook, one concern: fetches one run's summary (workflow, version, project, trigger, input,
 * output) by id. The per-node timeline is NOT here: `useRunTimeline` follows it, on Studio's shared
 * timeline model. Separate from `useWorkflowRuns` so a detail page doesn't pull in list state.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunDetail } from '@/shared/api/types';

/** The state `useRunDetail` exposes to the run-detail view. */
export interface UseRunDetailResult {
  run: RunDetail | null;
  isLoading: boolean;
  error: ApiError | null;
  /** Reads the summary again (e.g. once the run ends, so its output appears). */
  refresh(): void;
}

/**
 * Loads one run's detail by id.
 * @param runId The run to load, or `null`/`undefined` to skip fetching (e.g. before a route
 * param resolves).
 * @returns The run's detail, or loading/error state.
 */
export function useRunDetail(runId: string | null | undefined): UseRunDetailResult {
  const { workflowRunReadClient } = useClients();
  const [run, setRun] = useState<RunDetail | null>(null);
  const [isLoading, setIsLoading] = useState(Boolean(runId));
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  useEffect(() => {
    if (!runId) {
      setRun(null);
      setIsLoading(false);
      return;
    }

    let cancelled = false;
    // A refresh keeps the summary on screen while it re-reads; only a new run shows the loading state.
    if (refreshToken === 0) setIsLoading(true);
    setError(null);

    workflowRunReadClient
      .getRunDetail(runId)
      .then((detail) => {
        if (!cancelled) {
          setRun(detail);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setError(err instanceof ApiError ? err : new ApiError('Failed to load run detail.', null, 'unknown'));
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
  }, [workflowRunReadClient, runId, refreshToken]);

  return { run, isLoading, error, refresh };
}
