/**
 * File: useQueues.ts
 * One hook, one concern (SRP): lists queues for the ambient tenant. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { WorkQueueSummary } from '../api/IQueueClient';

export interface UseQueuesResult {
  queues: WorkQueueSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

export function useQueues(): UseQueuesResult {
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
      .listQueues()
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
  }, [queueClient, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { queues, isLoading, error, refresh };
}
