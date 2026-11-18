/**
 * File: HttpProjectClient.ts
 * The real `IProjectClient` implementation, against the real Gateway routes in `ProjectsController.cs`.
 */
import { apiFetch, fetchAllPages, fetchPage } from './httpClient';
import type { Paged } from './types';
import type { IProjectClient, ProjectMember, ProjectSummary } from './IProjectClient';

/** HTTP-backed `IProjectClient`. */
export class HttpProjectClient implements IProjectClient {
  /** @inheritdoc */
  listProjects(): Promise<ProjectSummary[]> {
    return apiFetch<ProjectSummary[]>('/api/v1/projects');
  }

  /** @inheritdoc */
  listArchivedProjects(): Promise<ProjectSummary[]> {
    return apiFetch<ProjectSummary[]>('/api/v1/projects?status=archived');
  }

  /** @inheritdoc */
  restoreProject(projectId: string): Promise<void> {
    return apiFetch(`/api/v1/projects/${encodeURIComponent(projectId)}/restore`, { method: 'POST' });
  }

  /** @inheritdoc */
  createProject(name: string, description: string | null): Promise<{ projectId: string }> {
    return apiFetch('/api/v1/projects', { method: 'POST', body: { name, description } });
  }

  /** @inheritdoc */
  archiveProject(projectId: string): Promise<void> {
    return apiFetch(`/api/v1/projects/${encodeURIComponent(projectId)}/archive`, { method: 'POST' });
  }

  /** @inheritdoc */
  updateProject(projectId: string, name: string, description: string | null): Promise<void> {
    return apiFetch(`/api/v1/projects/${encodeURIComponent(projectId)}`, { method: 'PUT', body: { name, description } });
  }

  /** @inheritdoc */
  listMembers(projectId: string): Promise<ProjectMember[]> {
    return fetchAllPages<ProjectMember>(`/api/v1/projects/${encodeURIComponent(projectId)}/members`);
  }

  /** @inheritdoc */
  listMembersPage(projectId: string, page: number, pageSize: number): Promise<Paged<ProjectMember>> {
    return fetchPage<ProjectMember>(`/api/v1/projects/${encodeURIComponent(projectId)}/members`, page, pageSize);
  }

  /** @inheritdoc */
  addMember(projectId: string, userId: string, personaRoleId: string): Promise<void> {
    return apiFetch(`/api/v1/projects/${encodeURIComponent(projectId)}/members`, {
      method: 'POST',
      body: { userId, personaRoleId },
    });
  }

  /** @inheritdoc */
  removeMember(projectId: string, userId: string): Promise<void> {
    return apiFetch(`/api/v1/projects/${encodeURIComponent(projectId)}/members/${encodeURIComponent(userId)}`, {
      method: 'DELETE',
    });
  }
}
