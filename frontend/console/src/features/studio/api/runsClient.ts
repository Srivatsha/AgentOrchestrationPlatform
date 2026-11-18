// File: runsClient.ts
// The ONE runs client, shared by Studio's run panel and Console's Execution section (spec §22: no
// second client): start, cancel and run-again (IWorkflowRunControlClient) plus the timeline read
// (IRunTimelineReadClient). Run-list/summary reads live in Console's IWorkflowRunReadClient.
// Every call goes to the Web API Gateway through
// Console's `/api` proxy. The tenant and the caller come from the bearer token, never from anything
// sent here. Starting a run always executes the version PROMOTED to the Gateway's environment (see
// runView.ts's RUN_ENVIRONMENT) - there is deliberately no parameter to run a draft.

import { apiFetch } from '@/shared/api/httpClient';
import type { RunTimelineDto } from '../domain/runs/runView';

/**
 * Write operations on a run (component-technical-specification.md §22). Kept apart from the
 * read-only contracts so a view that only displays runs never imports write capability (ISP).
 */
export interface IWorkflowRunControlClient {
  /**
   * Starts a run of `workflowId`'s promoted version with `inputPayloadJson` as its input.
   * Throws `ApiError` (404 when nothing is promoted, 429 when the tenant is at its run quota).
   */
  startRun(workflowId: string, inputPayloadJson: string): Promise<{ runId: string }>;
  /**
   * Asks for a run to be cancelled (cooperative: the run finishes its current step, cleans up,
   * then ends `Cancelled`). Resolves once the Gateway accepted the request (202); the run is NOT
   * cancelled yet. Throws `ApiError` (409 when the run already ended, 403 when not permitted).
   */
  cancelRun(runId: string, reason?: string): Promise<void>;
  /**
   * Starts a new run with the source run's recorded input, against the workflow's CURRENTLY
   * promoted version (not necessarily the version the source run used). Throws `ApiError`
   * (409 when nothing is promoted or the source run has no recorded input).
   */
  rerun(runId: string): Promise<{ runId: string }>;
}

/** Read-only access to a run's status and per-node timeline. */
export interface IRunTimelineReadClient {
  /** Reads a run's status and per-node timeline. */
  getTimeline(runId: string, signal?: AbortSignal): Promise<RunTimelineDto>;
}

/** Everything Studio's run panel needs: start and cancel a run, and read its timeline. */
export interface IRunsClient extends IWorkflowRunControlClient, IRunTimelineReadClient {}

/** The real HTTP implementation. */
export class HttpRunsClient implements IRunsClient {
  /** @inheritdoc */
  async cancelRun(runId: string, reason?: string): Promise<void> {
    // One key per call: the Gateway treats a repeat of the same key as the same request.
    await apiFetch(`/api/v1/runs/${encodeURIComponent(runId)}/cancel`, {
      method: 'POST',
      body: reason ? { reason } : {},
      idempotencyKey: `console-cancel-${crypto.randomUUID()}`,
    });
  }

  /** @inheritdoc */
  rerun(runId: string): Promise<{ runId: string }> {
    return apiFetch<{ runId: string }>(`/api/v1/runs/${encodeURIComponent(runId)}/rerun`, {
      method: 'POST',
      body: {},
      idempotencyKey: `console-rerun-${crypto.randomUUID()}`,
    });
  }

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
