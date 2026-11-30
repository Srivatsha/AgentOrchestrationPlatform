// File: workflowStudioChatClient.ts
// Client for the real POST /api/v1/workflow-studio/chat endpoint (WorkflowStudioChatController) -
// Agent Studio's right-pane AI assistant, merged into Console 2026-10-30. Calls through
// Console's own `apiFetch` (proxied to the Gateway, signed-in session's bearer token attached
// automatically), the same pattern connectorCatalogClient.ts now uses.

import { apiFetch } from '@/shared/api/httpClient';

/** One turn of the chat conversation. */
export interface ChatMessage {
  readonly role: 'user' | 'assistant';
  readonly content: string;
}

/** The outcome of one chat turn - mirrors WorkflowStudioChatHttpResponse exactly. */
export type ChatTurnResult =
  | { readonly kind: 'replied'; readonly content: string }
  | { readonly kind: 'error'; readonly message: string; readonly code?: 'ProviderKeyMissing' };

/** The prefix the Gateway puts on `errorMessage` when no provider key is available for the workflow's project. */
export const PROVIDER_KEY_MISSING_PREFIX = 'ProviderKeyMissing:';

/** Submits a chat turn - the current graph plus the conversation so far - to the real LLM Gateway pipeline. */
export interface IWorkflowStudioChatClient {
  /**
   * @param workflowGraphJson The current graph, grounding the assistant's reply.
   * @param messages The conversation so far.
   * @param availableNodeTypesDescription Added 2026-11-01: a compact, generated-from-the-live-registry
   * description of every node type the assistant may propose adding (see
   * aiWorkflowEditParser.ts's describeNodeTypesForPrompt) - lets the server-side system prompt
   * teach the model real, valid typeIds/property schemas instead of guessing.
   * @param sessionId When supplied, the server verifies the caller owns (or was shared) the session
   * and persists this turn into it, so a reload restores the transcript. Absent = ephemeral chat.
   * @param workflowId Added 2026-11-12 (build-llm-provider-settings): the open workflow, so the server attributes
   * the call's usage and key choice to that workflow's project. Omitted when the workflow is not saved yet.
   * @param projectContext Added 2026-11-29 (17e): a bounded, sanitized text of the NAMES of the open project's queues, agents, tools,
   * approved connections and assets (never ids or values), sent as data so the assistant can refer to things by name. Omitted = none.
   */
  sendTurn(
    workflowGraphJson: string,
    messages: readonly ChatMessage[],
    availableNodeTypesDescription: string,
    sessionId?: string | null,
    workflowId?: string | null,
    projectContext?: string | null,
  ): Promise<ChatTurnResult>;
}

/** Wire shape for the response body. */
interface WorkflowStudioChatHttpResponse {
  completionText: string | null;
  isError: boolean;
  errorMessage: string | null;
}

/** The real HTTP implementation. */
export class HttpWorkflowStudioChatClient implements IWorkflowStudioChatClient {
  /**
   * Sends one chat turn.
   *
   * Steps:
   * 1. POST the graph JSON plus the conversation to the real endpoint.
   * 1c. Include the project context only when there is one (an absent field keeps the request as it was).
   * 1b. Include the workflow's id (or null) so usage is attributed to its project.
   * 2. Map its always-200, `isError`-discriminated response to `ChatTurnResult` - a real provider
   *    failure (e.g. no API key configured in this environment) surfaces as `{ kind: 'error' }`,
   *    never a fabricated reply.
   */
  async sendTurn(
    workflowGraphJson: string,
    messages: readonly ChatMessage[],
    availableNodeTypesDescription: string,
    sessionId?: string | null,
    workflowId?: string | null,
    projectContext?: string | null,
  ): Promise<ChatTurnResult> {
    const body = await apiFetch<WorkflowStudioChatHttpResponse>('/api/v1/workflow-studio/chat', {
      method: 'POST',
      body: { workflowGraphJson, messages, availableNodeTypesDescription, sessionId: sessionId ?? null, workflowId: workflowId ?? null, ...(projectContext ? { projectContext } : {}) },
    });
    if (body.isError || body.completionText === null) {
      const message = body.errorMessage ?? 'The assistant could not reply.';
      return message.startsWith(PROVIDER_KEY_MISSING_PREFIX) ? { kind: 'error', message, code: 'ProviderKeyMissing' } : { kind: 'error', message };
    }
    return { kind: 'replied', content: body.completionText };
  }
}
