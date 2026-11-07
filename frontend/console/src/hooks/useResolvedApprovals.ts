/**
 * File: useResolvedApprovals.ts
 * Lists the approval history (tasks already decided, or closed with a cancelled run) for the inbox's
 * Resolved view. Read-only and separate from `useApprovalTasks` so a pending-only screen never loads it.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { ApprovalTask } from '../api/types';

/** What `useResolvedApprovals` exposes to the Resolved view. */
export interface UseResolvedApprovalsResult {
  tasks: ApprovalTask[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads the resolved approval tasks, newest first.
 * @param enabled When false nothing is fetched (the Resolved tab is not open), so the Gateway is
 * only asked for history when a person looks at it.
 * @returns The tasks, loading and error state, and a manual refresh.
 * @remarks
 * Steps:
 * 1. When enabled, call `listResolvedTasks` and keep the rows.
 * 2. Turn any failure into an `ApiError` so the view can tell 403 from a generic error.
 * 3. Ignore a response that arrives after the view changed or unmounted.
 */
export function useResolvedApprovals(enabled: boolean): UseResolvedApprovalsResult {
  const { approvalClient } = useClients();
  const [tasks, setTasks] = useState<ApprovalTask[]>([]);
  const [isLoading, setIsLoading] = useState(enabled);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    if (!enabled) {
      return;
    }
    let cancelled = false;
    setIsLoading(true);
    setError(null);
    approvalClient
      .listResolvedTasks()
      .then((result) => {
        if (!cancelled) setTasks(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load resolved approvals.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [approvalClient, enabled, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { tasks, isLoading, error, refresh };
}
