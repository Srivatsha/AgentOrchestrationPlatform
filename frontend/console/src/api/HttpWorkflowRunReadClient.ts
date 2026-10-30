/**
 * File: HttpWorkflowRunReadClient.ts
 * The real `IWorkflowRunReadClient` implementation, against the gateway contract specified in
 * component-technical-specification.md §1. Corrected 2026-10-30: `listRuns` now calls a real
 * `GET /api/v1/runs` (RunsController.ListRuns) -- no longer a gap MSW had to stand in for.
 */
import { apiFetch } from './httpClient';
import { buildTimelineFromSummary, toRunSummary } from './mapping';
import type { RunDetail, RunSummaryHttpResponse, RunSummaryPage } from './types';
import type { IWorkflowRunReadClient } from './IWorkflowRunReadClient';

/** Wire shape for `GET /api/v1/runs` -- the paged list §1 specifies. Not yet real; see header. */
interface RunSummaryPageHttpResponse {
  items: RunSummaryHttpResponse[];
  nextCursor: string | null;
}

/** HTTP-backed `IWorkflowRunReadClient`, calling the real gateway (proxied in dev -- see
 * `vite.config.ts`). The tenant is never attached by this client: the gateway resolves it
 * server-side from the bearer token's `tenant_id` claim, per §1 Step 1's own wording and this
 * chunk's "no second tenant-resolution mechanism" boundary. */
export class HttpWorkflowRunReadClient implements IWorkflowRunReadClient {
  /** @inheritdoc */
  async listRuns(cursor: string | null, pageSize: number, projectId?: string | null): Promise<RunSummaryPage> {
    const params = new URLSearchParams({ pageSize: String(pageSize) });
    if (cursor) {
      params.set('cursor', cursor);
    }
    if (projectId) {
      params.set('projectId', projectId);
    }
    const page = await apiFetch<RunSummaryPageHttpResponse>(`/api/v1/runs?${params.toString()}`);
    return {
      items: page.items.map(toRunSummary),
      nextCursor: page.nextCursor,
    };
  }

  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Call the real `GET /api/v1/runs/{runId}` (tenant-scoped server-side, 404 if the run
   *    doesn't exist for the caller's tenant).
   * 2. Map the response to the `RunSummary` shape shared with `listRuns`.
   * 3. Synthesize a timeline from the fields actually present (see `buildTimelineFromSummary`'s
   *    own doc comment for exactly what this is and is not).
   */
  async getRunDetail(runId: string): Promise<RunDetail> {
    const dto = await apiFetch<RunSummaryHttpResponse>(`/api/v1/runs/${encodeURIComponent(runId)}`);
    const summary = toRunSummary(dto);
    return { ...summary, timeline: buildTimelineFromSummary(summary) };
  }
}
