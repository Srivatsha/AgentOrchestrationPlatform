// File: workflowDefinitionClient.ts
// Added 2026-10-30 (flat project scoping). Before this, there was no way at all to create a
// registry.WorkflowDefinitions row from the UI -- SaveDraftAsync has always required one to
// already exist (see WorkflowDefinitionEndpoints.cs's own header), and nothing else ever inserted
// one. A Project's "Workflows" tab calls createWorkflow to create one, then navigates into Studio
// to author its graph; listWorkflows backs that same tab's list. Same pattern as
// publishClient.ts: calls through Console's own `apiFetch` against the Registry's absolute base
// URL (its own CORS policy already allows Console's origin), never a manually-minted token.

import { apiFetch } from '../../api/httpClient';
import { ApiError } from '../../api/errors';
import { fromGraphDocumentJson, type GraphDocumentHttpResponseJson } from '../domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../domain/types';
import { API_BASE_URL } from './config';

/** One workflow definition, matching `WorkflowSummaryHttpDto` on the Registry. */
export interface WorkflowDefinitionSummary {
  workflowId: string;
  name: string;
  description: string | null;
  projectId: string | null;
  /** Absent or null when the workflow has no project or the caller cannot reach it. */
  projectName?: string | null;
  createdAtUtc: string;
}

/** Contract for creating, listing, and loading workflow definitions against the real Registry. */
export interface IWorkflowDefinitionClient {
  /** Creates a brand-new, empty workflow definition. Throws `ApiError` with status 409 if the name is not available in the workflow's project (the same name may exist in another project; the message stays generic: "That name isn't available in this project."). */
  createWorkflow(name: string, description: string | null, projectId: string | null, createdBy: string): Promise<{ workflowId: string }>;

  /** Lists workflow definitions, optionally narrowed to one project. */
  listWorkflows(projectId?: string | null): Promise<WorkflowDefinitionSummary[]>;

  /** Added 2026-11-01 (show workflow's real name instead of its raw id in Studio): looks up one
   * workflow's own summary by id, or `null` if it isn't visible to this tenant (a real 404, never
   * thrown as an error - the caller falls back to displaying the raw id). Lighter than
   * `listWorkflows` for the single-workflow case. */
  getWorkflow(workflowId: string): Promise<WorkflowDefinitionSummary | null>;

  /** Added 2026-10-30 (Workflow Studio UX pass): fetches the current draft graph for a workflow,
   * or `null` if it has never had a draft saved (a brand-new workflow) - see
   * `IWorkflowDefinitionStore.GetLatestDraftGraphAsync`'s own header for why this previously had
   * no endpoint, and no caller, at all. */
  getLatestDraft(workflowId: string): Promise<WorkflowGraph | null>;

  /** Added 2026-11-01 (Edit Workflow UX gap): renames a workflow and/or replaces its description
   * in place. Throws `ApiError` with status 409 if the new name is not available in the workflow's project (generic by design),
   * or 404 if the workflow isn't visible to this tenant. */
  updateWorkflow(workflowId: string, name: string, description: string | null): Promise<void>;

  /** Deletes a workflow: it can no longer be opened or started, while its history is kept. Throws
   * `ApiError` with status 404 if it isn't visible to this tenant or is already deleted. */
  deleteWorkflow(workflowId: string): Promise<void>;
}

/** The real HTTP implementation, calling the Registry's own endpoints directly. */
export class HttpWorkflowDefinitionClient implements IWorkflowDefinitionClient {
  /** @inheritdoc */
  createWorkflow(name: string, description: string | null, projectId: string | null, createdBy: string): Promise<{ workflowId: string }> {
    return apiFetch(`${API_BASE_URL}/api/v1/workflows`, {
      method: 'POST',
      body: { name, description, projectId, createdBy },
    });
  }

  /** @inheritdoc */
  listWorkflows(projectId?: string | null): Promise<WorkflowDefinitionSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<WorkflowDefinitionSummary[]>(`${API_BASE_URL}/api/v1/workflows${qs}`);
  }

  /** @inheritdoc */
  async getWorkflow(workflowId: string): Promise<WorkflowDefinitionSummary | null> {
    try {
      return await apiFetch<WorkflowDefinitionSummary>(`${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}`);
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) {
        return null;
      }
      throw e;
    }
  }

  /** @inheritdoc */
  async getLatestDraft(workflowId: string): Promise<WorkflowGraph | null> {
    const response = await apiFetch<GraphDocumentHttpResponseJson | undefined>(
      `${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions/draft`,
    );
    return response ? fromGraphDocumentJson(response) : null;
  }

  /** @inheritdoc */
  updateWorkflow(workflowId: string, name: string, description: string | null): Promise<void> {
    return apiFetch(`${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}`, {
      method: 'PUT',
      body: { name, description },
    });
  }

  /** @inheritdoc */
  deleteWorkflow(workflowId: string): Promise<void> {
    return apiFetch(`${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}`, {
      method: 'DELETE',
    });
  }
}
