/**
 * File: IAdminUsersClient.ts
 * Added 2026-11-13 (build-admin-users, Phase B). Contract for the user administration reads: the Admin-only
 * user list (the only route that returns email), the Admin-only list of who holds each persona, and the
 * name-only tenant directory that project owners use to pick a member. Authorization is the server's; the
 * Console only hides controls and shows 403 as an error.
 */

/** A persona reference on a user row. */
import type { Paged } from './types';

export interface UserPersonaRef {
  personaRoleId: string;
  name: string;
}

/** One tenant user as the Admin list shows them, matching `TenantUserAdminView` on the Gateway. */
export interface AdminUser {
  userId: string;
  displayName: string;
  email: string;
  personas: UserPersonaRef[];
  /** `Active` (holds a persona) or `NoPersona`. */
  status: string;
}

/** One person holding a persona (no email), matching `PersonaHolder`. */
export interface PersonaHolder {
  userId: string;
  displayName: string;
}

/** Who holds one persona, matching `PersonaHolders`. */
export interface PersonaHolders {
  personaRoleId: string;
  personaName: string;
  holders: PersonaHolder[];
}

/** A tenant member by name only (no email), from the Studio directory. */
export interface DirectoryMember {
  userId: string;
  displayName: string;
}

/** Contract for the user administration reads. */
export interface IAdminUsersClient {
  /** Lists the tenant's users with email and personas; `search` filters by name or email. Admin only. */
  listUsers(search?: string): Promise<AdminUser[]>;

  /** Lists ONE page of the tenant's users (the server pages and counts after applying `search`). Admin only. */
  listUsersPage(search: string | undefined, page: number, pageSize: number): Promise<Paged<AdminUser>>;

  /** Lists who holds each persona. Admin only. */
  listPersonaHolders(): Promise<PersonaHolders[]>;

  /** Lists the tenant's members by name only, for picking a project member. */
  listDirectory(): Promise<DirectoryMember[]>;
}
