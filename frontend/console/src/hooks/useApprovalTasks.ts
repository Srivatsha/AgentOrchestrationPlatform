/**
 * File: useApprovalTasks.ts
 * One hook, one concern: lists pending approval tasks for an assignee. Resolution itself is
 * `useResolveApproval`'s job (kept separate so a read-only inbox view never has to import
 * resolve's optimistic-update machinery).
 */
import { useCallback, useEffect, useState, type Dispatch, type SetStateAction } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { ApprovalTask } from '../api/types';

/** The state `useApprovalTasks` exposes to the task-inbox view. */
export interface UseApprovalTasksResult {
  tasks: ApprovalTask[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
  /** Lets `useResolveApproval` update the list in place after an optimistic resolve, without a
   * full refetch. Exposed here (rather than each view reaching into state itself) so there is
   * exactly one place that mutates this list's shape. */
  setTasks: Dispatch<SetStateAction<ApprovalTask[]>>;
}

/**
 * Loads pending approval tasks for the given assignee.
 * @param assignee The resolver identity to list tasks for (typically the signed-in user id).
 * @returns The assignee's tasks, loading/error state, and a manual refresh trigger.
 */
export function useApprovalTasks(assignee: string | null): UseApprovalTasksResult {
  const { approvalClient } = useClients();
  const [tasks, setTasks] = useState<ApprovalTask[]>([]);
  const [isLoading, setIsLoading] = useState(Boolean(assignee));
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    if (!assignee) {
      setTasks([]);
      setIsLoading(false);
      return;
    }

    let cancelled = false;
    setIsLoading(true);
    setError(null);

    approvalClient
      .listPendingTasks(assignee)
      .then((result) => {
        if (!cancelled) {
          setTasks(result);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setError(err instanceof ApiError ? err : new ApiError('Failed to load approval tasks.', null, 'unknown'));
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
  }, [approvalClient, assignee, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { tasks, isLoading, error, refresh, setTasks };
}
