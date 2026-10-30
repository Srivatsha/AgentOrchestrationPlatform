/**
 * File: IWorkflowRunReadClient.ts
 * The fixed contract from component-technical-specification.md §1 (verbatim, modulo the ISP
 * bullet's `IWorkflowReadClient`/`IWorkflowRunReadClient` naming nit -- the spec's own code block
 * and this chunk's brief both say `IWorkflowRunReadClient`, which wins). Kept in its own file,
 * one interface per file, so a component that only needs read access never pulls in publish/
 * promote types it has no business importing (ISP).
 */
import type { RunDetail, RunSummaryPage } from './types';

/**
 * Narrow read-only contract for workflow run data. Consumed by dashboard and history views.
 * Deliberately excludes publish/promote operations so a read-only view can never accidentally
 * import write capability.
 */
export interface IWorkflowRunReadClient {
  /**
   * Fetches a page of run summaries for the current tenant.
   * @param cursor Opaque pagination cursor from a previous page's `nextCursor`, or `null` for
   * the first page.
   * @param pageSize How many runs to return in this page.
   * @param projectId Added 2026-10-30 (flat project scoping): when given, narrows the list to
   * runs of workflows belonging to this project; when omitted/null, unfiltered.
   * @returns The requested page of run summaries.
   * @remarks
   * Steps:
   * 1. Resolve the active tenant ID from TenantContext (server-side: the gateway derives the
   *    tenant from the bearer token's `tenant_id` claim, never from a request parameter).
   * 2. Attach the pagination cursor, page size, and optional project filter to the request.
   * 3. Call `GET /api/v1/runs`, expecting a `RunSummaryPage`.
   * 4. Map API DTOs to the UI's `RunSummary` view model (dates parsed to `Date` objects, status
   *    validated against the closed `RunStatus` union).
   * 5. Return the page; throw `ApiError` on a non-2xx response.
   */
  listRuns(cursor: string | null, pageSize: number, projectId?: string | null): Promise<RunSummaryPage>;

  /**
   * Fetches full detail -- including the (currently summary-derived) execution timeline -- for
   * one run.
   * @param runId The run to fetch.
   * @returns The run's detail view model.
   */
  getRunDetail(runId: string): Promise<RunDetail>;
}
