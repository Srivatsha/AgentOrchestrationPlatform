/**
 * File: HttpProjectLinksClient.ts
 * Added 2026-11-26 (build-project-connections A8). The real `IProjectLinksClient` over the Gateway's project connection link routes,
 * through the shared `apiFetch` (bearer token, same-origin `/api` proxy, ProblemDetails mapped to `ApiError`). Bodies carry only ids
 * the person chose and the data scope: never a tenant, user, scope name, user name or password (the server takes the first two
 * from the token and derives the rest).
 */
import { apiFetch } from './httpClient';
import type {
  IProjectLinksClient,
  LinkChoices,
  LinkInput,
  LinkLoginCheckJob,
  LinkRequested,
  LinkRevisionView,
  LinkableConnection,
  PendingLink,
  ProjectLinkRow,
  ProjectSideLinkRow,
} from './IProjectLinksClient';

const LINKS = '/api/v1/connection-links';

/** Encodes one path segment. */
const seg = (id: string) => encodeURIComponent(id);

/** HTTP-backed `IProjectLinksClient`. */
export class HttpProjectLinksClient implements IProjectLinksClient {
  /**
   * Lists a connection's links.
   * @param connectionId The connection.
   * @returns The rows.
   */
  listForConnection(connectionId: string): Promise<ProjectLinkRow[]> {
    return apiFetch<ProjectLinkRow[]>(`/api/v1/connections/${seg(connectionId)}/project-links`);
  }

  /**
   * Lists a project's links.
   * @param projectId The project.
   * @returns The rows with their connection and usage.
   */
  listForProject(projectId: string): Promise<ProjectSideLinkRow[]> {
    return apiFetch<ProjectSideLinkRow[]>(`/api/v1/projects/${seg(projectId)}/connection-links`);
  }

  /**
   * Lists the connections a project may still be linked to.
   * @param projectId The project.
   * @returns The connections.
   */
  listLinkable(projectId: string): Promise<LinkableConnection[]> {
    return apiFetch<LinkableConnection[]>(`/api/v1/projects/${seg(projectId)}/linkable-connections`);
  }

  /**
   * Reads the Link screen's choices.
   * @param connectionId The connection.
   * @param projectId The project, or null for workflows outside a project (the parameter is then left out).
   * @returns The logins, operations and the add-login facts.
   */
  getChoices(connectionId: string, projectId: string | null): Promise<LinkChoices> {
    const qs = `connectionId=${encodeURIComponent(connectionId)}${projectId ? `&projectId=${encodeURIComponent(projectId)}` : ''}`;
    return apiFetch<LinkChoices>(`${LINKS}/choices?${qs}`);
  }

  /**
   * Requests a new link.
   * @param input The connection, project, login and data scope.
   * @returns The link and its Pending revision.
   */
  request(input: LinkInput & { connectionId: string; projectId: string | null }): Promise<LinkRequested> {
    return apiFetch<LinkRequested>(LINKS, { method: 'POST', body: input });
  }

  /**
   * Requests a change of a link.
   * @param linkId The link.
   * @param input The login and data after the change.
   * @returns The new Pending revision.
   */
  change(linkId: string, input: LinkInput): Promise<LinkRequested> {
    return apiFetch<LinkRequested>(`${LINKS}/${seg(linkId)}`, { method: 'PUT', body: input });
  }

  /**
   * Reads an approval view.
   * @param revisionId The revision.
   * @returns The view.
   */
  getRevision(revisionId: string): Promise<LinkRevisionView> {
    return apiFetch<LinkRevisionView>(`${LINKS}/revisions/${seg(revisionId)}`);
  }

  /**
   * Starts a read-only check of the revision's login.
   * @param revisionId The revision.
   * @returns The job id (202).
   */
  requestLoginCheck(revisionId: string): Promise<{ jobId: string }> {
    return apiFetch<{ jobId: string }>(`${LINKS}/revisions/${seg(revisionId)}/login-checks`, { method: 'POST' });
  }

  /**
   * Reads one login check job.
   * @param revisionId The revision.
   * @param jobId The job.
   * @returns The job state.
   */
  getLoginCheck(revisionId: string, jobId: string): Promise<LinkLoginCheckJob> {
    return apiFetch<LinkLoginCheckJob>(`${LINKS}/revisions/${seg(revisionId)}/login-checks/${seg(jobId)}`);
  }

  /**
   * Lists the pending revisions.
   * @returns The queue, newest first.
   */
  listPending(): Promise<PendingLink[]> {
    return apiFetch<PendingLink[]>(`${LINKS}/pending`);
  }

  /**
   * Approves a revision.
   * @param revisionId The revision.
   * @param comment An optional comment.
   */
  async approve(revisionId: string, comment?: string): Promise<void> {
    await apiFetch<void>(`${LINKS}/revisions/${seg(revisionId)}/approve`, { method: 'POST', body: { comment: comment || null } });
  }

  /**
   * Rejects a revision.
   * @param revisionId The revision.
   * @param comment An optional comment.
   */
  async reject(revisionId: string, comment?: string): Promise<void> {
    await apiFetch<void>(`${LINKS}/revisions/${seg(revisionId)}/reject`, { method: 'POST', body: { comment: comment || null } });
  }

  /**
   * Withdraws a pending revision.
   * @param revisionId The revision.
   */
  async withdraw(revisionId: string): Promise<void> {
    await apiFetch<void>(`${LINKS}/revisions/${seg(revisionId)}/withdraw`, { method: 'POST' });
  }

  /**
   * Removes a link.
   * @param linkId The link.
   */
  async remove(linkId: string): Promise<void> {
    await apiFetch<void>(`${LINKS}/${seg(linkId)}`, { method: 'DELETE' });
  }
}
