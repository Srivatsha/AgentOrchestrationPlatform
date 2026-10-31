// File: workflowDefinitionClient.ts
// Added 2026-10-30 (flat project scoping). Before this, there was no way at all to create a
// registry.WorkflowDefinitions row from the UI -- SaveDraftAsync has always required one to
// already exist (see WorkflowDefinitionEndpoints.cs's own header), and nothing else ever inserted
// one. A Project's "Workflows" tab calls createWorkflow to create one, then navigates into Studio
// to author its graph; listWorkflows backs that same tab's list. Same pattern as
// publishClient.ts: calls through Console's own `apiFetch` against the Registry's absolute base
// URL (its own CORS policy already allows Console's origin), never a manually-minted token.

import { apiFetch } from '../../api/httpClient';
import { fromGraphDocumentJson, type GraphDocumentHttpResponseJson } from '../domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../domain/types';
import { WORKFLOW_REGISTRY_BASE_URL } from './config';

/** One workflow definition, matching `WorkflowSummaryHttpDto` on the Registry. */
export interface WorkflowDefinitionSummary {
  workflowId: string;
  name: string;
  description: string | null;
  projectId: string | null;
  createdAtUtc: string;
}

/** Contract for creating, listing, and loading workflow definitions against the real Registry. */
export interface IWorkflowDefinitionClient {
  /** Creates a brand-new, empty workflow definition. Throws `ApiError` with status 409 if the name is already taken in this tenant. */
  createWorkflow(name: string, description: string | null, projectId: string | null, createdBy: string): Promise<{ workflowId: string }>;

  /** Lists workflow definitions, optionally narrowed to one project. */
  listWorkflows(projectId?: string | null): Promise<WorkflowDefinitionSummary[]>;

  /** Added 2026-10-30 (Workflow Studio UX pass): fetches the current draft graph for a workflow,
   * or `null` if it has never had a draft saved (a brand-new workflow) - see
   * `IWorkflowDefinitionStore.GetLatestDraftGraphAsync`'s own header for why this previously had
   * no endpoint, and no caller, at all. */
  getLatestDraft(workflowId: string): Promise<WorkflowGraph | null>;
}

/** The real HTTP implementation, calling the Registry's own endpoints directly. */
export class HttpWorkflowDefinitionClient implements IWorkflowDefinitionClient {
  /** @inheritdoc */
  createWorkflow(name: string, description: string | null, projectId: string | null, createdBy: string): Promise<{ workflowId: string }> {
    return apiFetch(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows`, {
      method: 'POST',
      body: { name, description, projectId, createdBy },
    });
  }

  /** @inheritdoc */
  listWorkflows(projectId?: string | null): Promise<WorkflowDefinitionSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<WorkflowDefinitionSummary[]>(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows${qs}`);
  }

  /** @inheritdoc */
  async getLatestDraft(workflowId: string): Promise<WorkflowGraph | null> {
    const response = await apiFetch<GraphDocumentHttpResponseJson | undefined>(
      `${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions/draft`,
    );
    return response ? fromGraphDocumentJson(response) : null;
  }
}
