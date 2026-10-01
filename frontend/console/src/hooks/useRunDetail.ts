/**
 * File: useRunDetail.ts
 * One hook, one concern: fetches full detail (including the synthesized timeline) for a single
 * run. Separate from `useWorkflowRuns` so a detail page doesn't pull in list-pagination state it
 * doesn't need.
 */
import { useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { RunDetail } from '../api/types';

/** The state `useRunDetail` exposes to the run-detail view. */
export interface UseRunDetailResult {
  run: RunDetail | null;
  isLoading: boolean;
  error: ApiError | null;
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

  useEffect(() => {
    if (!runId) {
      setRun(null);
      setIsLoading(false);
      return;
    }

    let cancelled = false;
    setIsLoading(true);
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
  }, [workflowRunReadClient, runId]);

  return { run, isLoading, error };
}
