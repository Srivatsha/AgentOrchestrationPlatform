// File: chatSessionsClient.ts
// Client for the persisted-chat endpoints (WorkflowStudioChatSessionsController,
// /api/v1/workflow-studio/sessions): create, list (mine + shared with me), load, share, revoke.
// Goes through Console's apiFetch like every other client. Also owns resumeOrCreateSession, the
// pure-over-the-client rule for "which session does the chat panel open on?", kept here (not in
// the React hook) so it is unit-tested with a fake client.

import { apiFetch } from '@/shared/api/httpClient';

/** One row of the session switcher - mirrors ChatSessionSummary on the Gateway (camelCase JSON). */
export interface ChatSessionSummary {
  readonly sessionId: string;
  readonly title: string;
  readonly projectId: string | null;
  readonly workflowId: string | null;
  readonly updatedAt: string;
  /** Whether the signed-in user owns it (false = shared with me). */
  readonly isOwner: boolean;
  /** The owner, so a shared-with-me session can be labelled with who owns it. */
  readonly ownerUserId: string;
}

/** One persisted message. */
export interface ChatSessionMessage {
  readonly role: 'user' | 'assistant';
  readonly content: string;
  readonly createdAt: string;
}

/** A full session: transcript plus sharing info (sharedWithUserIds is only populated for the owner). */
export interface ChatSessionDetail {
  readonly sessionId: string;
  readonly title: string;
  readonly projectId: string | null;
  readonly workflowId: string | null;
  readonly ownerUserId: string;
  readonly isOwner: boolean;
  readonly messages: readonly ChatSessionMessage[];
  readonly sharedWithUserIds: readonly string[];
}

/** Where a new session is scoped. */
export interface ChatSessionScope {
  readonly projectId: string | null;
  readonly workflowId: string;
}

/** Contract for the chat-sessions endpoints - injected so tests can supply a fake. */
export interface IChatSessionsClient {
  /** Lists sessions the caller owns or was shared, newest-active first, for one workflow. */
  listSessions(scope: { projectId?: string | null; workflowId: string }): Promise<ChatSessionSummary[]>;
  /** Creates a session owned by the caller. */
  createSession(scope: ChatSessionScope, title: string): Promise<{ sessionId: string }>;
  /** Loads a session with every message. Rejects with a 404 ApiError if not visible to the caller. */
  getSession(sessionId: string): Promise<ChatSessionDetail>;
  /** Shares with a user (owner-only; 403 otherwise). */
  shareSession(sessionId: string, userId: string): Promise<void>;
  /** Revokes a share (owner-only; 403 otherwise). */
  revokeShare(sessionId: string, userId: string): Promise<void>;
}

const BASE = '/api/v1/workflow-studio/sessions';

/** Real HTTP implementation. */
export class HttpChatSessionsClient implements IChatSessionsClient {
  /** @inheritdoc */
  listSessions(scope: { projectId?: string | null; workflowId: string }): Promise<ChatSessionSummary[]> {
    const query = new URLSearchParams({ workflowId: scope.workflowId });
    if (scope.projectId) query.set('projectId', scope.projectId);
    return apiFetch<ChatSessionSummary[]>(`${BASE}?${query.toString()}`);
  }

  /** @inheritdoc */
  createSession(scope: ChatSessionScope, title: string): Promise<{ sessionId: string }> {
    return apiFetch<{ sessionId: string }>(BASE, {
      method: 'POST',
      body: { projectId: scope.projectId, workflowId: scope.workflowId, title },
    });
  }

  /** @inheritdoc */
  async getSession(sessionId: string): Promise<ChatSessionDetail> {
    const body = await apiFetch<Omit<ChatSessionDetail, 'sharedWithUserIds'> & { sharedWithUserIds?: string[] | null }>(
      `${BASE}/${encodeURIComponent(sessionId)}`,
    );
    return { ...body, sharedWithUserIds: body.sharedWithUserIds ?? [] };
  }

  /** @inheritdoc */
  shareSession(sessionId: string, userId: string): Promise<void> {
    return apiFetch<void>(`${BASE}/${encodeURIComponent(sessionId)}/share`, { method: 'POST', body: { userId } });
  }

  /** @inheritdoc */
  revokeShare(sessionId: string, userId: string): Promise<void> {
    return apiFetch<void>(`${BASE}/${encodeURIComponent(sessionId)}/share/${encodeURIComponent(userId)}`, { method: 'DELETE' });
  }
}

/** True when `value` looks like a GUID - the Gateway's workflowId/projectId columns are uniqueidentifier, so only these can scope a persisted session. */
export function isGuid(value: string | null | undefined): value is string {
  return !!value && /^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$/.test(value);
}

/** The default title for a freshly created session. */
export function defaultSessionTitle(now: Date = new Date()): string {
  return `Chat ${now.toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}`;
}

/**
 * Picks the session the panel opens on for a workflow.
 *
 * Steps:
 * 1. List the sessions visible to the caller for this workflow (already newest-active first).
 * 2. Resume the most recent one the caller OWNS - a shared-with-me session is never auto-opened,
 *    so merely opening a workflow cannot drop you into someone else's conversation.
 * 3. If there is none, create one.
 *
 * @returns The chosen session id plus the list as it stands (including a newly created session).
 */
export async function resumeOrCreateSession(
  client: IChatSessionsClient,
  scope: ChatSessionScope,
  title: string = defaultSessionTitle(),
): Promise<{ sessionId: string; created: boolean; sessions: ChatSessionSummary[] }> {
  const sessions = await client.listSessions(scope);
  const mine = sessions.find((s) => s.isOwner);
  if (mine) {
    return { sessionId: mine.sessionId, created: false, sessions };
  }
  const { sessionId } = await client.createSession(scope, title);
  return { sessionId, created: true, sessions };
}
