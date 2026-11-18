/**
 * File: HttpRunStepDetailsClient.ts
 * The real `IRunStepDetailsClient`, calling the Gateway's step details route through Console's `/api`
 * proxy. The tenant and caller come from the bearer token, never from anything sent here.
 */
import { apiFetch } from './httpClient';
import type { IRunStepDetailsClient, RunStepDetailsDto } from './IRunStepDetailsClient';

/** HTTP-backed step details client. */
export class HttpRunStepDetailsClient implements IRunStepDetailsClient {
  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Encode the run id and node id into the path (node ids are free text) and send the visit as a query value.
   * 2. Return the parsed body; a non-2xx response throws `ApiError` from the shared fetch wrapper.
   */
  getStepDetails(runId: string, nodeId: string, visit: number, signal?: AbortSignal): Promise<RunStepDetailsDto> {
    const path = `/api/v1/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(nodeId)}?visit=${encodeURIComponent(String(visit))}`;
    return apiFetch<RunStepDetailsDto>(path, { signal });
  }
}
