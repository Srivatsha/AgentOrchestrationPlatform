// File: runsClient.ts
// Studio's client for starting a run and watching it. Both calls go to the Web API Gateway through
// Console's `/api` proxy. The tenant and the caller come from the bearer token, never from anything
// sent here. Starting a run always executes the version PROMOTED to the Gateway's environment (see
// runView.ts's RUN_ENVIRONMENT) - there is deliberately no parameter to run a draft.

import { apiFetch } from '../../api/httpClient';
import type { RunTimelineDto } from '../domain/runs/runView';

/** Contract for starting and reading runs. */
export interface IRunsClient {
  /**
   * Starts a run of `workflowId`'s promoted version with `inputPayloadJson` as its input.
   * Throws `ApiError` (404 when nothing is promoted, 429 when the tenant is at its run quota).
   */
  startRun(workflowId: string, inputPayloadJson: string): Promise<{ runId: string }>;
  /** Reads a run's status and per-node timeline. */
  getTimeline(runId: string, signal?: AbortSignal): Promise<RunTimelineDto>;
}

/** The real HTTP implementation. */
export class HttpRunsClient implements IRunsClient {
  /** @inheritdoc */
  startRun(workflowId: string, inputPayloadJson: string): Promise<{ runId: string }> {
    // A fresh key per click: each press of Run is a new run. (A retry of the SAME click would reuse
    // its key, but this client never retries on its own.)
    return apiFetch<{ runId: string }>('/api/v1/runs', {
      method: 'POST',
      body: { workflowId, inputPayloadJson },
      idempotencyKey: `studio-run-${crypto.randomUUID()}`,
    });
  }

  /** @inheritdoc */
  getTimeline(runId: string, signal?: AbortSignal): Promise<RunTimelineDto> {
    return apiFetch<RunTimelineDto>(`/api/v1/runs/${encodeURIComponent(runId)}/timeline`, { signal });
  }
}
