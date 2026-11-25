/**
 * File: IProjectClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Projects module, against the real Gateway routes
 * backed by build-projects-service (Tier 4).
 */

/** One project, matching `ProjectSummary` on the Gateway. */
import type { Paged } from './types';

export interface ProjectSummary {
  projectId: string;
  tenantId: string;
  name: string;
  description: string | null;
  statusCode: 'Active' | 'Archived';
  createdBy: string;
  createdAt: string;
  /** The list also returns these (additive, 2026-11-25); optional so older payloads and fixtures still type-check. */
  status?: 'Active' | 'Archived';
  workflowCount?: number;
  memberCount?: number;
  /** Runs started in the last 7 days. */
  runs7d?: number;
}

/** One project membership grant, matching `ProjectMember` on the Gateway. */
export interface ProjectMember {
  projectId: string;
  userId: string;
  personaRoleId: string;
  addedAt: string;
  /** The member's display name, resolved by the server within the tenant; absent or null when the user has no directory entry. */
  displayName?: string | null;
}

/** Contract for the Projects module. */
export interface IProjectClient {
  /** Lists the active projects the caller may see (the server filters by membership; an Admin sees all). */
  listProjects(): Promise<ProjectSummary[]>;

  /** Lists archived projects: all for an Admin, the caller's own for an owner (the server decides). */
  listArchivedProjects(): Promise<ProjectSummary[]>;

  /** Restores an archived project. Admin or owner only; a 403 surfaces as `ApiError`. */
  restoreProject(projectId: string): Promise<void>;

  /** Creates a project. Server-side requires the project-management permission; a 403 surfaces as `ApiError`. */
  createProject(name: string, description: string | null): Promise<{ projectId: string }>;

  /** Archives a project (soft, idempotent). */
  archiveProject(projectId: string): Promise<void>;

  /** Added 2026-11-01 (Edit Project UX gap): renames a project and/or replaces its description.
   * Server-side requires the project-management permission; a 403 surfaces as `ApiError`, and a name collision
   * within the tenant surfaces as a 409 `ApiError`. */
  updateProject(projectId: string, name: string, description: string | null): Promise<void>;

  /** Lists a project's members. */
  listMembers(projectId: string): Promise<ProjectMember[]>;

  /** Lists ONE page of a project's members (the server pages and counts them). */
  listMembersPage(projectId: string, page: number, pageSize: number): Promise<Paged<ProjectMember>>;

  /** Grants a persona to a user on a project. */
  addMember(projectId: string, userId: string, personaRoleId: string): Promise<void>;

  /** Revokes a user's membership on a project. */
  removeMember(projectId: string, userId: string): Promise<void>;
}
