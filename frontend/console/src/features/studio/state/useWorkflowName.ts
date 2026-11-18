// File: useWorkflowName.ts
// Added 2026-11-01 (show workflow's real name instead of its raw id in Studio). WorkflowStudioPage
// previously showed the raw workflowId GUID near its toolbar; this resolves the real display name
// instead. Reuses useWorkflowDefinitions(selectedProjectId) - the exact same hook/data
// StudioResourcesPanel.tsx already fetches for the selected project - for the common case where
// the open workflow belongs to that project. Only when it ISN'T found there (e.g. a direct
// ?workflowId= link with no project ever selected, or a cross-project link) does this fall back to
// one small single-workflow GET lookup (HttpWorkflowDefinitionClient.getWorkflow), rather than
// forcing a fetch of every workflow visible to the tenant.

import { useEffect, useState } from 'react';
import { useWorkflowDefinitions } from './useWorkflowDefinitions';
import { HttpWorkflowDefinitionClient } from '../api/workflowDefinitionClient';

const client = new HttpWorkflowDefinitionClient();

/**
 * Resolves the display name for Studio's currently open workflow.
 * @param workflowId The open workflow's id, or '' if none is open.
 * @param selectedProjectId The project scope held in the URL, or null if none is selected.
 * @returns The workflow's real name, or null while unresolved / if it couldn't be resolved at all
 * (callers fall back to displaying the raw id in that case).
 */
export function useWorkflowName(workflowId: string, selectedProjectId: string | null): string | null {
  return useWorkflowIdentity(workflowId, selectedProjectId).name;
}

/**
 * Resolves the open workflow's name and project name (names are only unique inside a project, so
 * the toolbar shows both).
 * @param workflowId The open workflow's id, or '' if none is open.
 * @param selectedProjectId The project scope held in the URL, or null if none is selected.
 * @returns The name and the project name; each null while unresolved or when unknown/unreachable.
 */
export function useWorkflowIdentity(workflowId: string, selectedProjectId: string | null): { name: string | null; projectName: string | null } {
  const { workflows, isLoading: listLoading } = useWorkflowDefinitions(selectedProjectId);
  const [fallbackName, setFallbackName] = useState<string | null>(null);
  const [fallbackProject, setFallbackProject] = useState<string | null>(null);

  const fromList = workflows.find((w) => w.workflowId === workflowId);
  const nameFromSelectedProjectList = fromList?.name ?? null;

  useEffect(() => {
    setFallbackName(null);
    setFallbackProject(null);
    // Wait for the project-scoped list to finish its own fetch first - while it's still loading,
    // "not found yet" doesn't mean "not found," and firing the fallback lookup here would call it
    // on every single render, never giving the (usually sufficient) list a chance to resolve it.
    if (!workflowId || listLoading || nameFromSelectedProjectList) {
      return;
    }

    let cancelled = false;
    client
      .getWorkflow(workflowId)
      .then((summary) => {
        if (!cancelled) {
          setFallbackName(summary?.name ?? null);
          setFallbackProject(summary?.projectName ?? null);
        }
      })
      .catch(() => {
        // A genuine failure (network/5xx) here just means the id keeps showing - never surface a
        // second error state for what is purely a display nicety.
      });

    return () => {
      cancelled = true;
    };
  }, [workflowId, listLoading, nameFromSelectedProjectList]);

  return fromList
    ? { name: nameFromSelectedProjectList, projectName: fromList.projectName ?? null }
    : { name: fallbackName, projectName: fallbackProject };
}
