/**
 * File: useWorkflowOptions.ts
 * One hook, one concern (SRP): lists the tenant's workflow definitions (optionally one project's)
 * so the Runs filter and the Start-a-run dialog can offer them by NAME. Uses Studio's workflow
 * definition client through `ClientProvider`; it does not read or change runs.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { WorkflowDefinitionSummary } from '@/features/studio/api/workflowDefinitionClient';

/** What `useWorkflowOptions` exposes. */
export interface UseWorkflowOptionsResult {
  workflows: WorkflowDefinitionSummary[];
  isLoading: boolean;
  error: ApiError | null;
}

/**
 * Loads workflow definitions, narrowed to `projectId` when given.
 * @param projectId Restrict to this project, or null/undefined for all of the tenant's workflows.
 * @returns The workflows plus loading and error state.
 */
export function useWorkflowOptions(projectId?: string | null): UseWorkflowOptionsResult {
  const { workflowDefinitionClient } = useClients();
  const [workflows, setWorkflows] = useState<WorkflowDefinitionSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);
    workflowDefinitionClient
      .listWorkflows(projectId ?? null)
      .then((list) => {
        if (!cancelled) setWorkflows(list);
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
  }, [workflowDefinitionClient, projectId]);

  return { workflows, isLoading, error };
}
