/**
 * File: ICredentialLoginsClient.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The Console's contract for logins by name: whether this platform
 * takes logins from the Console, the saved logins of a connection type (Credential assets, by name), adding a login (the user
 * name and password travel once, in the request body, to the vault) and replacing one. No response type here has a user name,
 * password or secret member: the server never returns them. The server derives the scope and the target type; the client
 * never sends either. Shapes mirror the Platform API's camelCase JSON (`/api/v1/credential-logins`).
 */

/** The connection types that can have a login (the type card's key). */
export type LoginConnectionType = 'browser' | 'sql-server' | 'mailbox';

/** What the platform says about adding logins from the Console. */
export interface LoginCapabilities {
  /** True when the platform's vault takes logins from the Console. */
  canAdd: boolean;
  /** A fixed code such as LOGIN_STORE_NOT_CONFIGURED when canAdd is false, else null. */
  reason: string | null;
}

/** One saved login: a Credential asset, never a value. */
export interface SavedLogin {
  assetId: string;
  name: string;
  projectId: string | null;
  targetType: string;
  scopeName: string;
  /** How many connections use this login. */
  connectionCount: number;
  /** How many approved (Active) connections use this login; replacing it needs publish permission when above 0. */
  activeConnectionCount?: number;
}

/** The body of an Add a login call. The user name and password are sent once and never kept by the Console. */
export interface AddLoginInput {
  connectionType: LoginConnectionType;
  connectionName: string;
  loginName: string;
  username: string;
  password: string;
}

/** What Add a login returns: names only. */
export interface AddedLogin {
  assetId: string;
  loginName: string;
  targetType: string;
  scopeName: string;
}

/** The login calls. Every method rejects with an `ApiError` (its `code` and, for a 400, `field` say what was wrong). */
export interface ICredentialLoginsClient {
  /** Says whether Add a login and Replace login are available. */
  getCapabilities(): Promise<LoginCapabilities>;
  /** Lists the saved logins of one connection type. */
  list(connectionType: LoginConnectionType): Promise<SavedLogin[]>;
  /** Stores a new login in the vault and creates its Credential asset (201). */
  add(input: AddLoginInput): Promise<AddedLogin>;
  /** Replaces the stored login of a saved login (204). */
  replace(assetId: string, input: { username: string; password: string }): Promise<void>;
}
