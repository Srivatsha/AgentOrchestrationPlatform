// File: useWorkflowDefinitions.ts
// Added 2026-10-30 (flat project scoping). One hook, one concern (SRP): lists workflow
// definitions, optionally scoped to one project. Mirrors frontend/console/src/features/studio/hooks/useAssets.ts's
// own `refreshToken`-driven shape.

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import { HttpWorkflowDefinitionClient, type WorkflowDefinitionSummary } from '../api/workflowDefinitionClient';

const client = new HttpWorkflowDefinitionClient();

export interface UseWorkflowDefinitionsResult {
  workflows: WorkflowDefinitionSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/** Lists workflow definitions, optionally narrowed to `projectId`. */
export function useWorkflowDefinitions(projectId?: string | null): UseWorkflowDefinitionsResult {
  const [workflows, setWorkflows] = useState<WorkflowDefinitionSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    client
      .listWorkflows(projectId)
      .then((result) => {
        if (!cancelled) setWorkflows(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load workflows.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [projectId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { workflows, isLoading, error, refresh };
}
