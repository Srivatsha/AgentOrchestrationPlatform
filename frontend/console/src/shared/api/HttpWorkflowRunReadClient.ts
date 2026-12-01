/**
 * File: HttpWorkflowRunReadClient.ts
 * The real `IWorkflowRunReadClient` implementation, against the gateway contract specified in
 * component-technical-specification.md §1. Corrected 2026-10-30: `listRuns` now calls a real
 * `GET /api/v1/runs` (RunsController.ListRuns) -- no longer a gap MSW had to stand in for.
 */
import { apiFetch } from './httpClient';
import { toRunSummary } from './mapping';
import type { RunDetail, RunListFilter, RunSummaryHttpResponse, RunSummaryPage } from './types';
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
  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Always send `pageSize`; add `cursor` and each filter only when it has a value, so an unset
   *    filter is simply absent (the Gateway reads absence as "no filter").
   * 2. Call `GET /api/v1/runs`; filtering and paging happen on the server, never merged here.
   * 3. Map each item to the `RunSummary` view model and hand back `nextCursor` untouched.
   */
  async listRuns(cursor: string | null, pageSize: number, filter: RunListFilter = {}): Promise<RunSummaryPage> {
    const params = new URLSearchParams({ pageSize: String(pageSize) });
    if (cursor) params.set('cursor', cursor);
    for (const key of ['projectId', 'status', 'workflowId', 'from', 'to', 'startedByKind'] as const) {
      const value = filter[key];
      if (value) params.set(key, value);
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
   * 1. Call `GET /api/v1/runs/{runId}` (tenant-scoped server-side, 404 if the run doesn't exist
   *    for the caller's tenant).
   * 2. Map the response to the shared `RunSummary` shape. The per-node timeline is deliberately
   *    not built here; it comes from the shared timeline client.
   */
  async getRunDetail(runId: string): Promise<RunDetail> {
    const dto = await apiFetch<RunSummaryHttpResponse>(`/api/v1/runs/${encodeURIComponent(runId)}`);
    return toRunSummary(dto);
  }
}
