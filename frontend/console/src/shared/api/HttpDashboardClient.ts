/**
 * File: HttpDashboardClient.ts
 * The real `IDashboardClient` implementation, against the real `GET /api/v1/dashboard/summary` --
 * unlike the run-list/approval-inbox endpoints, this one genuinely exists on the Gateway today, so
 * this client is never mock-backed.
 */
import { apiFetch } from './httpClient';
import type { DashboardDaily, DashboardSummary, IDashboardClient, ProjectMetricsSummary } from './IDashboardClient';

/** HTTP-backed `IDashboardClient`. */
export class HttpDashboardClient implements IDashboardClient {
  /** @inheritdoc */
  async getSummary(windowDays: number, projectId?: string | null): Promise<DashboardSummary> {
    // Steps: append projectId (encoded) only when one is selected.
    const project = projectId ? `&projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<DashboardSummary>(`/api/v1/dashboard/summary?windowDays=${windowDays}${project}`);
  }

  /** @inheritdoc */
  async getProjectMetrics(projectId: string): Promise<ProjectMetricsSummary> {
    return apiFetch<ProjectMetricsSummary>(`/api/v1/projects/${encodeURIComponent(projectId)}/metrics`);
  }

  /** @inheritdoc */
  async getDaily(days: 7 | 30, projectId?: string | null): Promise<DashboardDaily> {
    // Steps: send `days`; append projectId (encoded) only when one is selected.
    const project = projectId ? `&projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<DashboardDaily>(`/api/v1/dashboard/daily?days=${days}${project}`);
  }
}
