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
// Bearer token note (revision cycle 1): saveDraft sends `Authorization: Bearer <accessToken>`
// because the target endpoint sits behind `UseTenantResolution()` in
// AgentPlatform.WorkflowRegistry.Api/Program.cs, whose only registered strategy
// (ClaimBasedTenantResolutionStrategy) reads `tenant_id` off a validated principal - exactly the
// same reason connectorCatalogClient.ts attaches a token to its own Gateway call. As of this
// revision, AgentPlatform.WorkflowRegistry.Api registers NO authentication handler at all, so this
// header is sent but not yet validated server-side - that is a logged defect in the already-
// Approved build-workflow-registry chunk (see .claude/build-status.md's Escalation log), not
// something this chunk is authorized to fix by adding an auth stack to the Registry host.

import { toSaveDraftHttpRequest } from '../domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../domain/types';
import { WORKFLOW_REGISTRY_BASE_URL } from './config';

/** The outcome of a publish attempt - a draft save, never a promotion (promotion is a separate, approval-gated action outside this chunk's scope). */
export type PublishResult =
  | { readonly kind: 'saved'; readonly workflowVersionId: string }
  | { readonly kind: 'workflow-not-found' }
  | { readonly kind: 'validation-rejected'; readonly error: string };

/** Submits a graph document to the real Workflow Registry - Studio's only knowledge of "how a graph gets persisted." */
export interface IWorkflowPublishClient {
  saveDraft(workflowId: string, graph: WorkflowGraph, authorId: string, accessToken: string): Promise<PublishResult>;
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
   * 2. POST it to the real Registry endpoint with the caller's bearer token attached (see this
   *    file's own header for why, and for the scope limit on what that token does today).
   * 3. Map the three real documented outcomes (200 OK, 404 workflow not visible to this tenant,
   *    422 structural validation failure server-side) to PublishResult - never let a 4xx/5xx
   *    surface as an unhandled exception to the caller.
   */
  async saveDraft(workflowId: string, graph: WorkflowGraph, authorId: string, accessToken: string): Promise<PublishResult> {
    const response = await fetch(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/${workflowId}/versions/draft`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${accessToken}` },
      body: JSON.stringify(toSaveDraftHttpRequest(graph, authorId)),
    });

    if (response.status === 404) {
      return { kind: 'workflow-not-found' };
    }
    if (response.status === 422) {
      const body = (await response.json().catch(() => ({ error: 'Unknown validation error.' }))) as { error: string };
      return { kind: 'validation-rejected', error: body.error };
    }
    if (!response.ok) {
      throw new Error(`Save draft failed: HTTP ${response.status}`);
    }

    const body = (await response.json()) as { workflowVersionId: string };
    return { kind: 'saved', workflowVersionId: body.workflowVersionId };
  }
}
