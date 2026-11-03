// File: publishClient.ts
// The real IWorkflowPublishClient - component-technical-specification.md §2's own DIP bullet:
// "Studio depends on IWorkflowPublishClient (an abstraction) to submit a graph; it has no direct
// knowledge of the Registry's storage format." The interface lives here (not in domain/) because
// it is inseparable from the one concrete HTTP implementation calling the real
// POST /api/v1/workflows/{workflowId}/versions/draft endpoint
// (AgentPlatform.WorkflowRegistry.Api/Endpoints/WorkflowDefinitionEndpoints.cs) - a fake
// implementation for component tests lives alongside its test file instead, per the same pattern
// IWorkflowRunService's own fakes use server-side.
//
// Adapted (2026-10-30) for the Console merge: saveDraft now calls through Console's own
// `apiFetch` (frontend/console/src/api/httpClient.ts) against the Registry's absolute base URL
// (WORKFLOW_REGISTRY_BASE_URL in ./config) instead of a standalone `fetch` with a manually-minted
// bearer token. `apiFetch` already attaches the signed-in session's real token, and the
// Registry's own CORS policy (AgentPlatform.WorkflowRegistry.Api/Program.cs's
// BrowserClientsCorsPolicy) already allows Console's origin by name -- the same reason
// connectorCatalogClient.ts no longer needs a manually-minted dev token either. `apiFetch` throws
// a classified `ApiError` on any non-2xx response (see ../../api/errors.ts), so the 404/422
// branches below are now `ApiError.status` checks instead of raw `Response.status` checks.

import { apiFetch } from '../../api/httpClient';
import { ApiError } from '../../api/errors';
import { toSaveDraftHttpRequest } from '../domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../domain/types';
import { WORKFLOW_REGISTRY_BASE_URL } from './config';

/** The outcome of a publish attempt - a draft save, never a promotion (promotion is a separate, approval-gated action outside this chunk's scope). */
export type PublishResult =
  | { readonly kind: 'saved'; readonly workflowVersionId: string }
  | { readonly kind: 'workflow-not-found' }
  | { readonly kind: 'validation-rejected'; readonly error: string }
  /** Added with optimistic concurrency: the Registry refused the save (HTTP 409) because a newer
   * version exists than the `baseVersionId` we sent - someone else saved since we loaded. The save
   * did NOT happen; the caller must let the author choose how to resolve it. */
  | { readonly kind: 'conflict'; readonly message: string };

/** Submits a graph document to the real Workflow Registry - Studio's only knowledge of "how a graph gets persisted." */
export interface IWorkflowPublishClient {
  /** `baseVersionId` is the version this editor loaded or last saved; the Registry answers 409 (a
   * 'conflict' result) if a newer version exists. Omit/null to save unconditionally. */
  saveDraft(workflowId: string, graph: WorkflowGraph, authorId: string, baseVersionId?: string | null): Promise<PublishResult>;
}

/** The real HTTP implementation, calling the Registry's own save-draft endpoint directly. */
export class HttpWorkflowPublishClient implements IWorkflowPublishClient {
  /**
   * Saves a draft version of the given graph.
   *
   * Steps:
   * 1. Serialize the graph to the exact SaveDraftHttpRequest wire shape
   *    (graphDocumentMapper.toSaveDraftHttpRequest) - the same mapper
   *    serializationRoundTrip.test.ts proves lossless.
   * 2. POST it to the real Registry endpoint through `apiFetch` (signed-in session's bearer token
   *    attached automatically).
   * 3. Map the real documented outcomes (200 OK, 404 workflow not visible to this tenant,
   *    409 a newer version exists than baseVersionId, 422 structural validation failure) to PublishResult - never let a 4xx/5xx
   *    surface as an unhandled exception to the caller.
   */
  async saveDraft(workflowId: string, graph: WorkflowGraph, authorId: string, baseVersionId?: string | null): Promise<PublishResult> {
    try {
      const body = await apiFetch<{ workflowVersionId: string }>(
        `${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/${workflowId}/versions/draft`,
        // authorId is sent for older Registry builds only; the server takes the author from the
        // token's claims and ignores it. baseVersionId is the optimistic-concurrency token.
        { method: 'POST', body: { ...toSaveDraftHttpRequest(graph, authorId), ...(baseVersionId ? { baseVersionId } : {}) } },
      );
      return { kind: 'saved', workflowVersionId: body.workflowVersionId };
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) {
        return { kind: 'workflow-not-found' };
      }
      if (err instanceof ApiError && err.status === 409) {
        return { kind: 'conflict', message: err.message };
      }
      if (err instanceof ApiError && err.status === 422) {
        return { kind: 'validation-rejected', error: err.message };
      }
      throw err;
    }
  }
}
