/**
 * File: IPersonaClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Personas module -- the highest-blast-radius module
 * in this app (component-technical-specification.md §1's addendum). Against the real Gateway
 * routes backed by build-identity-access-service (Tier 4).
 */

/** One persona and the full permission set it grants, matching `Persona` on the Gateway. */
export interface Persona {
  roleId: string;
  name: string;
  permissionCodes: string[];
}

/** Contract for the Personas module. */
export interface IPersonaClient {
  /** Lists every persona and what it grants. Not tenant-varying. */
  listPersonas(): Promise<Persona[]>;

  /** Lists the personas currently assigned to one user in the ambient tenant. */
  listAssigned(userId: string): Promise<Persona[]>;

  /** Grants a persona to a user. Server-side requires the persona-management permission. */
  assign(userId: string, personaRoleId: string): Promise<void>;

  /** Revokes a user's persona grant. Rejected server-side if this would leave the tenant with zero Admins. */
  revoke(userId: string, personaRoleId: string): Promise<void>;
}
