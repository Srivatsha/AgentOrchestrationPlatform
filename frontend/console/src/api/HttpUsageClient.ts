/**
 * File: HttpUsageClient.ts
 * The real `IUsageClient`, against `UsageController` (`GET /api/v1/usage`). Added 2026-11-12
 * (build-llm-provider-settings).
 */
import { apiFetch } from './httpClient';
import type { IUsageClient, UsageQuery, UsageReport } from './IUsageClient';

/** HTTP-backed `IUsageClient`. */
export class HttpUsageClient implements IUsageClient {
  /**
   * Fetches the usage report.
   * @param query Date range, optional project and the grouping.
   * @returns The report.
   * @remarks
   * Steps:
   * 1. Build the query string from the range, the optional project and the comma-joined grouping.
   * 2. GET it.
   */
  getUsage(query: UsageQuery): Promise<UsageReport> {
    const qs = new URLSearchParams({ from: query.from, to: query.to, groupBy: query.groupBy.join(',') });
    if (query.projectId) qs.set('projectId', query.projectId);
    return apiFetch<UsageReport>(`/api/v1/usage?${qs.toString()}`);
  }
}
