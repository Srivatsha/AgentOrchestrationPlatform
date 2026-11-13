/**
 * File: HttpAgentCatalogClient.ts
 * The real `IAgentCatalogClient`, against the Gateway's `AgentsController` routes. It goes through
 * `apiFetch`, so the bearer token, error classification (403 becomes kind `forbidden`) and the
 * same-origin `/api` proxy are the same as every other Console client.
 */
import { apiFetch } from './httpClient';
import type { AgentCatalogDetail, AgentCatalogSummary, AgentToolCallSettings, IAgentCatalogClient } from './IAgentCatalogClient';

/** HTTP-backed `IAgentCatalogClient`. */
export class HttpAgentCatalogClient implements IAgentCatalogClient {
  /**
   * Lists agents.
   * @param projectId Optional project filter, sent as a query string.
   * @returns The agent summaries.
   * @remarks Steps: build the optional `?projectId=` query, then GET it.
   */
  listAgents(projectId?: string | null): Promise<AgentCatalogSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<AgentCatalogSummary[]>(`/api/v1/agents${qs}`);
  }

  /**
   * Reads one agent with its versions.
   * @param agentId The agent id.
   * @returns The agent and every version.
   */
  getAgent(agentId: string): Promise<AgentCatalogDetail> {
    return apiFetch<AgentCatalogDetail>(`/api/v1/agents/${encodeURIComponent(agentId)}`);
  }

  /**
   * Reads the tenant's tool-call maximum.
   * @returns The tenant maximum and the platform defaults.
   * @remarks Steps: GET the settings route; a non-administrator gets a 403, surfaced as an `ApiError` of kind `forbidden`.
   */
  getToolCallSettings(): Promise<AgentToolCallSettings> {
    return apiFetch<AgentToolCallSettings>('/api/v1/agents/settings');
  }
}
