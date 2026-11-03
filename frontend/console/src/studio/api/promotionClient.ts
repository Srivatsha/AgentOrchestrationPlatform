// File: promotionClient.ts
// Studio's client for the Registry's promote and rollback actions. The approver is NEVER sent: the
// Registry reads it from the bearer token, because maker-checker compares approver with author and
// a client-chosen approver would defeat it. The Registry's domain refusals come back as HTTP 409
// (maker-checker) / 404 (nothing to roll back to) with the human-readable reason in the response
// title; this client turns them into a discriminated result the UI shows verbatim instead of
// throwing, so a refusal is never mistaken for a crash and never worked around.

import { apiFetch } from '../../api/httpClient';
import { ApiError } from '../../api/errors';
import { WORKFLOW_REGISTRY_BASE_URL } from './config';
import type { EnvironmentName } from './versionsClient';

/** Outcome of a promote or rollback attempt. */
export type PromotionResult =
  | { readonly kind: 'done' }
  /** The tenant's maker-checker policy forbids this caller from approving this action (HTTP 409). */
  | { readonly kind: 'maker-checker-rejected'; readonly message: string }
  /** The version, workflow, or rollback target does not exist (HTTP 404). */
  | { readonly kind: 'not-found'; readonly message: string }
  /** Any other refusal (e.g. 400 for an invalid environment, 401/403). */
  | { readonly kind: 'rejected'; readonly message: string };

/** Contract for promoting and rolling back. */
export interface IPromotionClient {
  /** Makes `versionId` the live version in `environment`. */
  promote(versionId: string, environment: EnvironmentName): Promise<PromotionResult>;
  /** Returns `environment` of `workflowId` to the version that was live before the current one. */
  rollback(workflowId: string, environment: EnvironmentName): Promise<PromotionResult>;
}

/** Maps a thrown ApiError to a PromotionResult; rethrows anything that is not an ApiError (network, bugs). */
function toResult(err: unknown): PromotionResult {
  if (err instanceof ApiError) {
    if (err.status === 409) return { kind: 'maker-checker-rejected', message: err.message };
    if (err.status === 404) return { kind: 'not-found', message: err.message };
    if (err.status !== null) return { kind: 'rejected', message: err.message };
  }
  throw err;
}

/** The real HTTP implementation. */
export class HttpPromotionClient implements IPromotionClient {
  /** @inheritdoc */
  async promote(versionId: string, environment: EnvironmentName): Promise<PromotionResult> {
    try {
      await apiFetch(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/versions/${encodeURIComponent(versionId)}/promote`, {
        method: 'POST',
        body: { environment },
      });
      return { kind: 'done' };
    } catch (err) {
      return toResult(err);
    }
  }

  /** @inheritdoc */
  async rollback(workflowId: string, environment: EnvironmentName): Promise<PromotionResult> {
    try {
      await apiFetch(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/rollback`, {
        method: 'POST',
        body: { environment },
      });
      return { kind: 'done' };
    } catch (err) {
      return toResult(err);
    }
  }
}
