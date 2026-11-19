/**
 * File: HttpAgentTemplateClient.ts
 * Added 2026-11-19 (build-starter-agents). The real `IAgentTemplateClient`, against the Gateway's `AgentTemplatesController`.
 * It goes through `apiFetch`, so the bearer token, error classification and the same-origin `/api` proxy are the same as every
 * other Console client. The body carries choices only (name, project, alias, limits); tenant and author come from the session.
 */
import { apiFetch } from './httpClient';
import type { AgentTemplateDetail, AgentTemplateSummary, IAgentTemplateClient, UseAgentTemplateInput, UseAgentTemplateResult } from './IAgentTemplateClient';

/** HTTP-backed `IAgentTemplateClient`. */
export class HttpAgentTemplateClient implements IAgentTemplateClient {
  /**
   * Lists the shipped templates.
   * @returns The template summaries.
   * @remarks Steps: GET the list, unwrap `items`.
   */
  async listTemplates(): Promise<AgentTemplateSummary[]> {
    const body = await apiFetch<{ items: AgentTemplateSummary[] }>('/api/v1/agent-templates');
    return body.items;
  }

  /**
   * Reads one template in full.
   * @param templateId The template id.
   * @returns The detail.
   */
  getTemplate(templateId: string): Promise<AgentTemplateDetail> {
    return apiFetch<AgentTemplateDetail>(`/api/v1/agent-templates/${encodeURIComponent(templateId)}`);
  }

  /**
   * Copies a template into the tenant as a Draft agent.
   * @param templateId The template id.
   * @param input The optional name, project, alias and limits.
   * @returns The created draft, the tools and the next steps.
   */
  useTemplate(templateId: string, input: UseAgentTemplateInput): Promise<UseAgentTemplateResult> {
    return apiFetch<UseAgentTemplateResult>(`/api/v1/agent-templates/${encodeURIComponent(templateId)}/use`, { method: 'POST', body: input });
  }
}
