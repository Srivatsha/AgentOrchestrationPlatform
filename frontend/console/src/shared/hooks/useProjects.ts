/**
 * File: useProjects.ts
 * One hook, one concern (SRP): lists projects for the ambient tenant. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 * Updated 2026-11-11 (build-tenant-switcher): also refetches when the acting tenant changes and drops the
 * previous tenant's list at once, so no consumer (even one outside the keyed page outlet) shows stale data.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { useTenantId } from '@/features/auth/TenantContext';
import { ApiError } from '@/shared/api/errors';
import type { ProjectSummary } from '@/shared/api/IProjectClient';

export interface UseProjectsResult {
  projects: ProjectSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Lists the ambient tenant's projects.
 * @returns The projects, loading and error state, and a `refresh` function.
 * @remarks
 * Steps:
 * 1. Read the current tenant id; it is an effect dependency alongside the client and the refresh token.
 * 2. On any dependency change, clear the list and error, mark loading, and call `listProjects`.
 * 3. Ignore a response that arrives after the effect was cleaned up (an older tenant's late answer).
 */
export function useProjects(): UseProjectsResult {
  const { projectClient } = useClients();
  const tenantId = useTenantId();
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setProjects([]);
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
  }, [projectClient, tenantId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { projects, isLoading, error, refresh };
}
