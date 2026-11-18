/**
 * File: HttpToolCatalogClient.ts
 * Added 2026-11-13 (build-library-console). The real `IToolCatalogClient`, against the Gateway's `ToolsController`.
 * It goes through `apiFetch`, so the bearer token, error classification (403 becomes kind `forbidden`) and the
 * same-origin `/api` proxy are the same as every other Console client. Request bodies carry content only and a
 * credential POINTER (target type and scope name); there is no field that could carry a secret.
 */
import { apiFetch, fetchAllPages, fetchPage } from './httpClient';
import type { Paged } from './types';
import type { IToolCatalogClient, ToolAgentUsage, ToolDetail, ToolDraftInput, ToolSummary, ToolVersionDefinition } from './IToolCatalogClient';

/** HTTP-backed `IToolCatalogClient`. */
export class HttpToolCatalogClient implements IToolCatalogClient {
  /**
   * Lists tools.
   * @param options Optional project filter and the archived toggle.
   * @returns The tool summaries.
   * @remarks Steps: build the query from the options that are set (`includeArchived` only when true), then GET it.
   */
  listTools(options: { projectId?: string | null; includeArchived?: boolean } = {}): Promise<ToolSummary[]> {
    const params = new URLSearchParams();
    if (options.projectId) params.set('projectId', options.projectId);
    if (options.includeArchived) params.set('includeArchived', 'true');
    const qs = params.toString();
    return fetchAllPages<ToolSummary>(`/api/v1/tools${qs ? `?${qs}` : ''}`);
  }

  /**
   * Lists ONE page of tools.
   * @param options Optional project filter and the archived toggle.
   * @param page The 1-based page.
   * @param pageSize Rows per page.
   * @returns The page and the server's total.
   */
  listToolsPage(options: { projectId?: string | null; includeArchived?: boolean } = {}, page: number, pageSize: number): Promise<Paged<ToolSummary>> {
    const params = new URLSearchParams();
    if (options.projectId) params.set('projectId', options.projectId);
    if (options.includeArchived) params.set('includeArchived', 'true');
    const qs = params.toString();
    return fetchPage<ToolSummary>(`/api/v1/tools${qs ? `?${qs}` : ''}`, page, pageSize);
  }

  /**
   * Reads one tool with its versions.
   * @param toolId The tool id.
   * @returns The tool and every version.
   */
  getTool(toolId: string): Promise<ToolDetail> {
    return apiFetch<ToolDetail>(`/api/v1/tools/${encodeURIComponent(toolId)}`);
  }

  /**
   * Reads one tool version.
   * @param toolVersionId The version id.
   * @returns The version.
   */
  getToolVersion(toolVersionId: string): Promise<ToolVersionDefinition> {
    return apiFetch<ToolVersionDefinition>(`/api/v1/tools/versions/${encodeURIComponent(toolVersionId)}`);
  }

  /**
   * Creates a tool.
   * @param input Project (or null for tenant-wide), name and description.
   * @returns The new tool's id.
   */
  createTool(input: { projectId: string | null; name: string; description: string }): Promise<{ toolId: string }> {
    return apiFetch<{ toolId: string }>('/api/v1/tools', { method: 'POST', body: input });
  }

  /**
   * Saves the tool's draft.
   * @param toolId The tool id.
   * @param draft The draft content (connector, JSON texts, side effect, credential pointer).
   * @returns The draft version's id.
   */
  saveToolDraft(toolId: string, draft: ToolDraftInput): Promise<{ toolVersionId: string }> {
    return apiFetch<{ toolVersionId: string }>(`/api/v1/tools/${encodeURIComponent(toolId)}/draft`, { method: 'PUT', body: draft });
  }

  /**
   * Publishes a draft tool version.
   * @param toolVersionId The draft version id.
   * @param rowVersion The row version the reviewer saw, sent quoted as `If-Match`.
   */
  async publishToolVersion(toolVersionId: string, rowVersion: string): Promise<void> {
    await apiFetch<void>(`/api/v1/tools/versions/${encodeURIComponent(toolVersionId)}/publish`, {
      method: 'POST',
      headers: { 'If-Match': `"${rowVersion}"` },
    });
  }

  /**
   * Archives a tool.
   * @param toolId The tool id.
   */
  async archiveTool(toolId: string): Promise<void> {
    await apiFetch<void>(`/api/v1/tools/${encodeURIComponent(toolId)}/archive`, { method: 'POST' });
  }

  /**
   * Restores an archived tool.
   * @param toolId The tool id.
   */
  async unarchiveTool(toolId: string): Promise<void> {
    await apiFetch<void>(`/api/v1/tools/${encodeURIComponent(toolId)}/unarchive`, { method: 'POST' });
  }

  /**
   * Reads where a tool is used.
   * @param toolId The tool id.
   * @returns The agent versions pinning any of its versions.
   */
  async getToolUsage(toolId: string): Promise<ToolAgentUsage[]> {
    const body = await apiFetch<{ agents: ToolAgentUsage[] }>(`/api/v1/tools/${encodeURIComponent(toolId)}/usage`);
    return body.agents;
  }
}
