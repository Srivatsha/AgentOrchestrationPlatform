/**
 * File: useWorkflowRuns.ts
 * One hook, one concern (SRP): fetches a page of run summaries. Does not own auth-token refresh
 * or approval-resolution logic -- those are `useAuth`/`useResolveApproval`'s jobs.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { RunSummary } from '../api/types';

/** The state `useWorkflowRuns` exposes to a run-list view. */
export interface UseWorkflowRunsResult {
  runs: RunSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads the first page of runs for the current tenant (tenant scoping happens server-side; this
 * hook never attaches a tenant id itself).
 * @param pageSize How many runs to request per page.
 * @param projectId Added 2026-10-30 (flat project scoping): when given, narrows the list to runs
 * of workflows belonging to this project.
 * @returns The current page's runs, loading/error state, and a manual refresh trigger.
 */
export function useWorkflowRuns(pageSize = 50, projectId?: string | null): UseWorkflowRunsResult {
  const { workflowRunReadClient } = useClients();
  const [runs, setRuns] = useState<RunSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    workflowRunReadClient
      .listRuns(null, pageSize, projectId)
      .then((page) => {
        if (!cancelled) {
          setRuns(page.items);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setError(err instanceof ApiError ? err : new ApiError('Failed to load runs.', null, 'unknown'));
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
  }, [workflowRunReadClient, pageSize, projectId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { runs, isLoading, error, refresh };
}
