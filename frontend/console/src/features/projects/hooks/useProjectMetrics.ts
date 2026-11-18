/**
 * File: useProjectMetrics.ts
 * Added 2026-10-30 (flat project scoping). One hook, one concern (SRP): fetches one project's
 * all-time metrics. Mirrors `useWorkflowRuns.ts`'s own `refreshToken`-driven shape. Returns `null`
 * (not loading, not an error) when `projectId` is null - the Projects page has nothing to fetch
 * before a project is selected.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ProjectMetricsSummary } from '@/shared/api/IDashboardClient';

/** What `useProjectMetrics` returns: the metrics (null until loaded or with no project), loading and error state, and a refresh trigger. */
export interface UseProjectMetricsResult {
  metrics: ProjectMetricsSummary | null;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads one project's all-time metrics.
 * @param projectId The project to load, or null when none is selected.
 * @returns The metrics, loading flag, error and a `refresh` function.
 * @remarks
 * Steps:
 * 1. With no project, clear the metrics and the loading and error state and fetch nothing.
 * 2. Otherwise mark loading, clear the error and call `getProjectMetrics`.
 * 3. Ignore a response that arrives after the project changed or the component unmounted.
 * 4. `refresh` bumps a token that re-runs the effect.
 */
export function useProjectMetrics(projectId: string | null): UseProjectMetricsResult {
  const { dashboardClient } = useClients();
  const [metrics, setMetrics] = useState<ProjectMetricsSummary | null>(null);
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    if (!projectId) {
      setMetrics(null);
      setIsLoading(false);
      setError(null);
      return;
    }

    let cancelled = false;
    setIsLoading(true);
    setError(null);

    dashboardClient
      .getProjectMetrics(projectId)
      .then((result) => {
        if (!cancelled) setMetrics(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load project metrics.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [dashboardClient, projectId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { metrics, isLoading, error, refresh };
}
