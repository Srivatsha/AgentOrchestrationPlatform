/**
 * File: HttpRunStepsClient.ts
 * The real `IRunStepsClient`, calling the Gateway's run steps routes through Console's `/api` proxy. The tenant and
 * caller come from the bearer token, never from anything sent here.
 */
import { apiFetch } from './httpClient';
import type { IRunStepsClient, RunPayloadDto, RunStepsPageDto, RunStepsQuery } from './IRunStepsClient';

/** HTTP-backed Steps tab client. */
export class HttpRunStepsClient implements IRunStepsClient {
  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Build the query string from the page, size and the filters that are set (empty filters are left out).
   * 2. Return the parsed body; a non-2xx response throws `ApiError` from the shared fetch wrapper.
   */
  getSteps(runId: string, query: RunStepsQuery, signal?: AbortSignal): Promise<RunStepsPageDto> {
    const params = new URLSearchParams({ page: String(query.page), pageSize: String(query.pageSize), outcome: query.outcome });
    if (query.kind) params.set('kind', query.kind);
    if (query.q.trim()) params.set('q', query.q.trim());
    return apiFetch<RunStepsPageDto>(`/api/v1/runs/${encodeURIComponent(runId)}/steps?${params.toString()}`, { signal });
  }

  /** @inheritdoc */
  getStepPayload(runId: string, nodeId: string, visit: number, part: 'input' | 'output', signal?: AbortSignal): Promise<RunPayloadDto> {
    return apiFetch<RunPayloadDto>(
      `/api/v1/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(nodeId)}/payload?visit=${visit}&part=${part}`,
      { signal },
    );
  }

  /** @inheritdoc */
  getToolCallPayload(runId: string, nodeId: string, index: number, visit: number, part: 'arguments' | 'result', signal?: AbortSignal): Promise<RunPayloadDto> {
    return apiFetch<RunPayloadDto>(
      `/api/v1/runs/${encodeURIComponent(runId)}/steps/${encodeURIComponent(nodeId)}/tool-calls/${index}/payload?visit=${visit}&part=${part}`,
      { signal },
    );
  }
}
