/**
 * File: HttpDashboardClient.ts
 * The real `IDashboardClient` implementation, against the real `GET /api/v1/dashboard/summary` --
 * unlike the run-list/approval-inbox endpoints, this one genuinely exists on the Gateway today, so
 * this client is never mock-backed.
 */
import { apiFetch } from './httpClient';
import type { DashboardSummary, IDashboardClient } from './IDashboardClient';

/** HTTP-backed `IDashboardClient`. */
export class HttpDashboardClient implements IDashboardClient {
  /** @inheritdoc */
  async getSummary(windowDays: number): Promise<DashboardSummary> {
    return apiFetch<DashboardSummary>(`/api/v1/dashboard/summary?windowDays=${windowDays}`);
  }
}
