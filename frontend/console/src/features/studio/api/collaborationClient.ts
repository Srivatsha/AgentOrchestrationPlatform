// File: collaborationClient.ts
// Client for Workflow Studio's collaboration endpoints (WorkflowStudioCollaborationController):
// threaded comments, the "who changed what" audit feed, and the tenant member directory. Goes through
// Console's `apiFetch` (bearer token attached). Identity and tenant are decided server-side from the
// token, so none of these calls ever sends a user or tenant id.

import { apiFetch } from '@/shared/api/httpClient';

/** One comment (root or reply) as the Gateway returns it. */
export interface WorkflowComment {
  readonly commentId: string;
  readonly workflowId: string;
  /** Null for a thread root. */
  readonly parentCommentId: string | null;
  /** Graph node id the thread is about, or null for the whole workflow. */
  readonly nodeId: string | null;
  readonly body: string;
  readonly authorId: string;
  readonly authorName: string;
  readonly createdAt: string;
  readonly editedAt: string | null;
  /** Set on a resolved thread root. */
  readonly resolvedAt: string | null;
  readonly resolvedBy: string | null;
}

/** One entry of the audit feed. */
export interface WorkflowAuditEvent {
  readonly kind: 'WorkflowCreated' | 'VersionSaved' | 'Promoted' | 'RolledBack' | string;
  readonly at: string;
  readonly actorId: string;
  readonly actorName: string;
  readonly summary: string;
  readonly versionNumber: number | null;
  readonly environment: string | null;
}

/** A tenant member: id and display name only (the server never returns an email here). */
export interface TenantMember {
  readonly userId: string;
  readonly displayName: string;
}

/** Collaboration operations; an interface so UI tests can supply a fake client. */
export interface ICollaborationClient {
  listComments(workflowId: string): Promise<WorkflowComment[]>;
  addComment(workflowId: string, body: string, nodeId: string | null, parentCommentId: string | null): Promise<WorkflowComment>;
  editComment(commentId: string, body: string): Promise<WorkflowComment>;
  deleteComment(commentId: string): Promise<void>;
  setResolved(commentId: string, resolved: boolean): Promise<WorkflowComment>;
  listAudit(workflowId: string): Promise<WorkflowAuditEvent[]>;
  listMembers(): Promise<TenantMember[]>;
}

const BASE = '/api/v1/workflow-studio';

/** The real HTTP implementation. */
export class HttpCollaborationClient implements ICollaborationClient {
  /** @inheritdoc */
  listComments(workflowId: string): Promise<WorkflowComment[]> {
    return apiFetch<WorkflowComment[]>(`${BASE}/workflows/${encodeURIComponent(workflowId)}/comments`);
  }

  /** @inheritdoc */
  addComment(workflowId: string, body: string, nodeId: string | null, parentCommentId: string | null): Promise<WorkflowComment> {
    return apiFetch<WorkflowComment>(`${BASE}/workflows/${encodeURIComponent(workflowId)}/comments`, {
      method: 'POST',
      body: { body, nodeId, parentCommentId },
    });
  }

  /** @inheritdoc */
  editComment(commentId: string, body: string): Promise<WorkflowComment> {
    return apiFetch<WorkflowComment>(`${BASE}/comments/${encodeURIComponent(commentId)}`, { method: 'PUT', body: { body } });
  }

  /** @inheritdoc */
  async deleteComment(commentId: string): Promise<void> {
    await apiFetch<void>(`${BASE}/comments/${encodeURIComponent(commentId)}`, { method: 'DELETE' });
  }

  /** @inheritdoc */
  setResolved(commentId: string, resolved: boolean): Promise<WorkflowComment> {
    return apiFetch<WorkflowComment>(`${BASE}/comments/${encodeURIComponent(commentId)}/resolution`, { method: 'PUT', body: { resolved } });
  }

  /** @inheritdoc */
  listAudit(workflowId: string): Promise<WorkflowAuditEvent[]> {
    return apiFetch<WorkflowAuditEvent[]>(`${BASE}/workflows/${encodeURIComponent(workflowId)}/audit`);
  }

  /** @inheritdoc */
  listMembers(): Promise<TenantMember[]> {
    return apiFetch<TenantMember[]>(`${BASE}/directory/members`);
  }
}
