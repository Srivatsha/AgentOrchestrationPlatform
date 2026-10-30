/**
 * File: useProjects.ts
 * One hook, one concern (SRP): lists projects for the ambient tenant. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { ProjectSummary } from '../api/IProjectClient';

export interface UseProjectsResult {
  projects: ProjectSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

export function useProjects(): UseProjectsResult {
  const { projectClient } = useClients();
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    projectClient
      .listProjects()
      .then((result) => {
        if (!cancelled) setProjects(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load projects.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [projectClient, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { projects, isLoading, error, refresh };
}
