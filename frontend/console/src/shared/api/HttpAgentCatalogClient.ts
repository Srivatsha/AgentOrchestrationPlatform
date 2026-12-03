/**
 * File: HttpAgentCatalogClient.ts
 * The real `IAgentAuthoringClient` (which includes Studio's read-only `IAgentCatalogClient`), against the
 * Gateway's `AgentsController` routes. It goes through `apiFetch`, so the bearer token, error classification
 * (403 becomes kind `forbidden`) and the same-origin `/api` proxy are the same as every other Console client.
 * Updated 2026-11-13 (build-library-console): the Agent Hub's full reads, create, save draft, publish
 * (with the `If-Match` row-version token), archive and where-used.
 * Updated 2026-11-20 (build-console-polish): `renameAgent` (PATCH name and description).
 * Updated 2026-12-03 (build-agents-as-tools 17.1b-2): kinds, the callable picker, a version's delegates, add and remove a pin, and the delegation depth setting.
 */
import { apiFetch, fetchAllPages, fetchPage } from './httpClient';
import type { Paged } from './types';
import type {
  AgentDelegate,
  AgentKind,
  AgentPublishResult,
  AgentPublishWarning,
  AgentCatalogDetail,
  AgentCatalogSummary,
  AgentDetail,
  AgentDraftInput,
  AgentSummary,
  AgentToolCallSettings,
  AgentWorkflowUsage,
  AgentWorkflowUsageList,
  IAgentAuthoringClient,
} from './IAgentCatalogClient';

/** HTTP-backed `IAgentAuthoringClient`. */
export class HttpAgentCatalogClient implements IAgentAuthoringClient {
  /**
   * Lists agents.
   * @param projectId Optional project filter, sent as a query string.
   * @returns The agent summaries.
   * @remarks Steps: build the optional `?projectId=` query, then GET it.
   */
  listAgents(projectId?: string | null): Promise<AgentCatalogSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return fetchAllPages<AgentCatalogSummary>(`/api/v1/agents${qs}`);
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

  /**
   * Reads the delegates a version pins.
   * @param agentVersionId The caller's version.
   * @returns The pinned callees with their contract fields.
   */
  async getVersionDelegates(agentVersionId: string): Promise<AgentDelegate[]> {
    const body = await apiFetch<{ delegates?: AgentDelegate[] }>(`/api/v1/agents/versions/${encodeURIComponent(agentVersionId)}/delegates`);
    return body.delegates ?? [];
  }

  /**
   * Lists the agent kinds.
   * @returns The kinds in the server's display order.
   */
  async listAgentKinds(): Promise<AgentKind[]> {
    const body = await apiFetch<{ kinds?: AgentKind[] }>('/api/v1/agents/kinds');
    return body.kinds ?? [];
  }

  /**
   * Lists the agents the given agent may call (the picker).
   * @param forAgentId The agent being edited.
   * @returns The callable and refused entries.
   */
  async listCallableAgents(forAgentId: string): Promise<AgentDelegate[]> {
    const body = await apiFetch<{ agents?: AgentDelegate[] }>(`/api/v1/agents/callable?forAgentId=${encodeURIComponent(forAgentId)}`);
    return body.agents ?? [];
  }

  /**
   * Pins a delegate on a draft version.
   * @param agentVersionId The draft version.
   * @param delegateVersionId The published callee version.
   * @returns The pins after the change.
   */
  async addDelegate(agentVersionId: string, delegateVersionId: string): Promise<AgentDelegate[]> {
    const body = await apiFetch<{ delegates?: AgentDelegate[] }>(`/api/v1/agents/versions/${encodeURIComponent(agentVersionId)}/delegates/${encodeURIComponent(delegateVersionId)}`, { method: 'PUT' });
    return body.delegates ?? [];
  }

  /**
   * Removes a delegate pin from a draft version.
   * @param agentVersionId The draft version.
   * @param delegateVersionId The callee version to unpin.
   */
  async removeDelegate(agentVersionId: string, delegateVersionId: string): Promise<void> {
    await apiFetch<void>(`/api/v1/agents/versions/${encodeURIComponent(agentVersionId)}/delegates/${encodeURIComponent(delegateVersionId)}`, { method: 'DELETE' });
  }

  /**
   * Sets the tenant's delegation depth limit.
   * @param maxDelegationDepth 1 to 3.
   * @returns The stored settings.
   */
  setDelegationDepth(maxDelegationDepth: number): Promise<AgentToolCallSettings> {
    return apiFetch<AgentToolCallSettings>('/api/v1/agents/settings/delegation', { method: 'PUT', body: { maxDelegationDepth } });
  }

  /**
   * Lists agents with the Agent Hub's extra fields.
   * @param projectId Optional project filter.
   * @returns The full summaries (the same route as `listAgents`).
   */
  listAgentSummaries(projectId?: string | null): Promise<AgentSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return fetchAllPages<AgentSummary>(`/api/v1/agents${qs}`);
  }

  /**
   * Lists ONE page of agent summaries.
   * @param projectId Optional project filter.
   * @param page The 1-based page.
   * @param pageSize Rows per page.
   * @returns The page and the server's total.
   */
  listAgentSummariesPage(projectId: string | null | undefined, page: number, pageSize: number): Promise<Paged<AgentSummary>> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return fetchPage<AgentSummary>(`/api/v1/agents${qs}`, page, pageSize);
  }

  /**
   * Reads one agent with every version in full.
   * @param agentId The agent id.
   * @returns The agent and its versions, drafts included.
   */
  getAgentDetail(agentId: string): Promise<AgentDetail> {
    return apiFetch<AgentDetail>(`/api/v1/agents/${encodeURIComponent(agentId)}`);
  }

  /**
   * Creates an agent. The body carries content only: owner and tenant come from the session on the server.
   * @param input Project (or null for tenant-wide), name and description.
   * @returns The new agent's id.
   */
  createAgent(input: { projectId: string | null; name: string; description: string | null }): Promise<{ agentId: string }> {
    return apiFetch<{ agentId: string }>('/api/v1/agents', { method: 'POST', body: input });
  }

  /**
   * Renames an agent and/or edits its description.
   * @param agentId The agent id (never changes).
   * @param input The new name and description; an empty description clears it.
   * @returns The updated agent with its versions.
   * @remarks Steps: PATCH the agent route with `{ name, description }`; the server answers 400/404/409 as `ApiError`s the caller words.
   */
  renameAgent(agentId: string, input: { name: string; description: string }): Promise<AgentDetail> {
    return apiFetch<AgentDetail>(`/api/v1/agents/${encodeURIComponent(agentId)}`, { method: 'PATCH', body: { name: input.name, description: input.description } });
  }

  /**
   * Saves the agent's draft.
   * @param agentId The agent id.
   * @param draft The draft content.
   * @returns The draft version's id.
   */
  saveAgentDraft(agentId: string, draft: AgentDraftInput): Promise<{ agentVersionId: string }> {
    return apiFetch<{ agentVersionId: string }>(`/api/v1/agents/${encodeURIComponent(agentId)}/draft`, { method: 'PUT', body: draft });
  }

  /**
   * Publishes a draft version.
   * @param agentVersionId The draft version id.
   * @param rowVersion The row version the reviewer saw, sent quoted as `If-Match`.
   * @returns The non-blocking warnings; empty when the server answered 204.
   * @remarks
   * Steps:
   * 1. POST the publish route with `If-Match: "<rowVersion>"`; the server answers 428/400/409 when the token is missing, malformed or stale.
   * 2. A 204 has no body (apiFetch gives undefined): no warnings. A 200 carries `{ warnings: [{ code, message }] }`.
   */
  async publishAgentVersion(agentVersionId: string, rowVersion: string): Promise<AgentPublishResult> {
    const body = await apiFetch<{ warnings?: AgentPublishWarning[] } | undefined>(`/api/v1/agents/versions/${encodeURIComponent(agentVersionId)}/publish`, {
      method: 'POST',
      headers: { 'If-Match': `"${rowVersion}"` },
    });
    return { warnings: Array.isArray(body?.warnings) ? body.warnings : [] };
  }

  /**
   * Archives an agent.
   * @param agentId The agent id.
   */
  async archiveAgent(agentId: string): Promise<void> {
    await apiFetch<void>(`/api/v1/agents/${encodeURIComponent(agentId)}/archive`, { method: 'POST' });
  }

  /**
   * Reads where an agent is used.
   * @param agentId The agent id.
   * @returns The workflow versions pinning any of its versions; the array carries `truncated: true` when the server's cap was reached.
   * @remarks
   * Steps:
   * 1. Fetch the usage body.
   * 2. Return the workflows array, setting `truncated` on it only when the server reported true.
   */
  async getAgentUsage(agentId: string): Promise<AgentWorkflowUsageList> {
    const body = await apiFetch<{ workflows: AgentWorkflowUsage[]; truncated?: boolean }>(`/api/v1/agents/${encodeURIComponent(agentId)}/usage`);
    const list: AgentWorkflowUsageList = body.workflows;
    if (body.truncated === true) list.truncated = true;
    return list;
  }
}
