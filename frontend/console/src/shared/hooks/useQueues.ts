/**
 * File: useQueues.ts
 * One hook, one concern (SRP): lists queues for the ambient tenant. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { WorkQueueSummary } from '@/shared/api/IQueueClient';

export interface UseQueuesResult {
  queues: WorkQueueSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/** Added 2026-10-30 (flat project scoping): `projectId` optionally narrows the list, the same
 * `refreshToken`-driven shape as every other list hook in this app. */
export function useQueues(projectId?: string | null): UseQueuesResult {
  const { queueClient } = useClients();
  const [queues, setQueues] = useState<WorkQueueSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    queueClient
      .listQueues(projectId)
      .then((result) => {
        if (!cancelled) setQueues(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load queues.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [queueClient, projectId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { queues, isLoading, error, refresh };
}
