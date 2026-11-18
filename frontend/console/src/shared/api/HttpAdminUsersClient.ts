/**
 * File: HttpAdminUsersClient.ts
 * The real `IAdminUsersClient`, against `AdminUsersController` (`/api/v1/admin/...`) and the name-only Studio
 * directory (`/api/v1/workflow-studio/directory/members`) on the Gateway.
 */
import { apiFetch, fetchAllPages, fetchPage } from './httpClient';
import type { Paged } from './types';
import type { AdminUser, DirectoryMember, IAdminUsersClient, PersonaHolders } from './IAdminUsersClient';

/** HTTP-backed `IAdminUsersClient`. */
export class HttpAdminUsersClient implements IAdminUsersClient {
  /** @inheritdoc */
  listUsers(search?: string): Promise<AdminUser[]> {
    const q = search && search.trim() ? `?search=${encodeURIComponent(search.trim())}` : '';
    return fetchAllPages<AdminUser>(`/api/v1/admin/users${q}`);
  }

  /** @inheritdoc */
  listUsersPage(search: string | undefined, page: number, pageSize: number): Promise<Paged<AdminUser>> {
    const q = search && search.trim() ? `?search=${encodeURIComponent(search.trim())}` : '';
    return fetchPage<AdminUser>(`/api/v1/admin/users${q}`, page, pageSize);
  }

  /** @inheritdoc */
  listPersonaHolders(): Promise<PersonaHolders[]> {
    return apiFetch<PersonaHolders[]>('/api/v1/admin/personas/holders');
  }

  /** @inheritdoc */
  listDirectory(): Promise<DirectoryMember[]> {
    return apiFetch<DirectoryMember[]>('/api/v1/workflow-studio/directory/members');
  }
}
