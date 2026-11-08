/**
 * File: IProjectClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Projects module, against the real Gateway routes
 * backed by build-projects-service (Tier 4).
 */

/** One project, matching `ProjectSummary` on the Gateway. */
export interface ProjectSummary {
  projectId: string;
  tenantId: string;
  name: string;
  description: string | null;
  statusCode: 'Active' | 'Archived';
  createdBy: string;
  createdAt: string;
}

/** One project membership grant, matching `ProjectMember` on the Gateway. */
export interface ProjectMember {
  projectId: string;
  userId: string;
  personaRoleId: string;
  addedAt: string;
}

/** Contract for the Projects module. */
export interface IProjectClient {
  /** Lists every active project visible to the ambient tenant. */
  listProjects(): Promise<ProjectSummary[]>;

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

  /** Grants a persona to a user on a project. */
  addMember(projectId: string, userId: string, personaRoleId: string): Promise<void>;

  /** Revokes a user's membership on a project. */
  removeMember(projectId: string, userId: string): Promise<void>;
}
