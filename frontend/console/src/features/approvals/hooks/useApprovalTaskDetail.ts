/**
 * File: useApprovalTaskDetail.ts
 * Loads one approval task with its decision context (run input and preceding output) when a person
 * opens it, so the list itself stays light. The values are held exactly as the Gateway returned them.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ApprovalTaskDetail } from '@/shared/api/types';

/** What `useApprovalTaskDetail` exposes to the decision dialog. */
export interface UseApprovalTaskDetailResult {
  detail: ApprovalTaskDetail | null;
  isLoading: boolean;
  error: ApiError | null;
}

/**
 * Reads one task's detail.
 * @param taskId The task to read, or null to read nothing.
 * @returns The detail, loading and error state (a 404 arrives as an `ApiError` of kind `not-found`).
 * @remarks
 * Steps:
 * 1. When a task id is given, call `getTask` once for that id.
 * 2. Keep any failure as an `ApiError` for the dialog to word (403, 404, other).
 * 3. Drop a late response if the id changed or the dialog closed.
 */
export function useApprovalTaskDetail(taskId: string | null): UseApprovalTaskDetailResult {
  const { approvalClient } = useClients();
  const [detail, setDetail] = useState<ApprovalTaskDetail | null>(null);
  const [isLoading, setIsLoading] = useState(Boolean(taskId));
  const [error, setError] = useState<ApiError | null>(null);

  useEffect(() => {
    if (!taskId) {
      setDetail(null);
      setIsLoading(false);
      return;
    }
    let cancelled = false;
    setIsLoading(true);
    setError(null);
    setDetail(null);
    approvalClient
      .getTask(taskId)
      .then((result) => {
        if (!cancelled) setDetail(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load the approval details.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [approvalClient, taskId]);

  return { detail, isLoading, error };
}
