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
  /** The shared-login path: the connection's type and name. Not sent on the project path. */
  connectionType?: LoginConnectionType;
  connectionName?: string;
  /** The project path (with projectId): the connection's id; the server reads its name and type and ignores connectionType and connectionName there. */
  connectionId?: string;
  loginName: string;
  username: string;
  password: string;
  /** build-project-connections: the project the login is added for (the caller must be its admin); the asset is created in that project. Omit for a shared login. */
  projectId?: string | null;
}

/** One connection or project link a login signs in to (names only). */
export interface LoginUsageConnection {
  connectionId: string;
  connectionName: string;
  typeKey: string;
  /** The project of a link, or null for the connection's own login / workflows outside a project. */
  projectName: string | null;
  /** Approved or WaitingForApproval. */
  status: 'Approved' | 'WaitingForApproval' | string;
  /** link or connection. */
  via: 'link' | 'connection' | string;
}

/** Where a login is used (`GET /credential-logins/{assetId}/usage`). Never a value, never a user name. */
export interface LoginUsage {
  name: string;
  kindLabel: string;
  /** project or shared. */
  scope: string;
  lastChangedAt: string | null;
  lastChangedByName: string | null;
  connections: LoginUsageConnection[];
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
  /** Reads the connections and project links a login signs in to (build-project-connections). */
  getUsage(assetId: string): Promise<LoginUsage>;
}
