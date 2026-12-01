/**
 * File: mapping.ts
 * Wire-DTO -> view-model mapping shared by both real client implementations. Pulled out of the
 * clients themselves so `HttpWorkflowRunReadClient` stays focused on the two methods its
 * interface declares, not on parsing details.
 */
import { ApiError } from './errors';
import type { RunStatus, RunSummary, RunSummaryHttpResponse } from './types';

/** The closed set of statuses the gateway is allowed to report, mirroring `ref.RunStatusCodes`. */
const KNOWN_RUN_STATUSES: readonly RunStatus[] = [
  'Queued',
  'Dispatched',
  'Running',
  'Paused',
  'Retrying',
  'Completed',
  'Failed',
  'Cancelled',
];

/**
 * Validates a raw status string against the closed `RunStatus` union.
 * @param raw The `status` field from `RunSummaryHttpResponse`.
 * @returns The same value, narrowed to `RunStatus`.
 * @throws {ApiError} If the server reports a status this UI does not know about -- a real
 * schema/contract drift, surfaced as an error rather than silently rendered as a blank badge.
 */
export function parseRunStatus(raw: string): RunStatus {
  if ((KNOWN_RUN_STATUSES as readonly string[]).includes(raw)) {
    return raw as RunStatus;
  }
  throw new ApiError(`Unknown run status "${raw}" reported by the server.`, null, 'unknown');
}

/**
 * Maps the wire-level `RunSummaryHttpResponse` into the UI's `RunSummary` view model.
 * @param dto The response body from `GET /api/v1/runs/{runId}` (or one page item from
 * `GET /api/v1/runs`).
 * @returns The equivalent view model, with ISO date strings parsed to `Date` objects.
 */
export function toRunSummary(dto: RunSummaryHttpResponse): RunSummary {
  return {
    runId: dto.runId,
    status: parseRunStatus(dto.status),
    workflowVersionId: dto.workflowVersionId,
    startedAt: dto.startedAt ? new Date(dto.startedAt) : null,
    completedAt: dto.completedAt ? new Date(dto.completedAt) : null,
    outputPayloadJson: dto.outputPayloadJson,
    workflowId: dto.workflowId ?? null,
    workflowName: dto.workflowName ?? null,
    workflowVersionNumber: dto.workflowVersionNumber ?? null,
    projectId: dto.projectId ?? null,
    projectName: dto.projectName ?? null,
    trigger: dto.trigger ?? null,
    rerunOfRunId: dto.rerunOfRunId ?? null,
    cancellationRequested: dto.cancellationRequested ?? false,
    cancellationRequestedAt: dto.cancellationRequestedAt ? new Date(dto.cancellationRequestedAt) : null,
    inputPayloadJson: dto.inputPayloadJson ?? null,
    workflowDeleted: dto.workflowDeleted ?? false,
    outputWithheld: dto.outputWithheld ?? false,
    inputWithheld: dto.inputWithheld ?? false,
    failedStepId: dto.failedStepId ?? null,
    failedStepName: dto.failedStepName ?? null,
    failureReason: dto.failureReason ?? null,
    startedBy: dto.startedBy ?? null,
    ranOn: dto.ranOn ?? null,
    resumedOn: dto.resumedOn ?? null,
  };
}
