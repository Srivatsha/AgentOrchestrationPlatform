/**
 * File: ICredentialLoginsClient.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The Console's contract for logins by name: whether this caller may
 * create a login, the saved logins of a connection type (Credential assets, by name), and creating a login.
 * Revision 3 (build-project-connections, owner 2026-11-26): logins live only in the vault. Creating a login sends a name and a
 * kind and NEVER a value; the answer names the vault entry the vault team stores it under and the fields to store. Replace is
 * retired (the route answers 410) and removed here. A login's vault status is asked with a check the Credential Broker answers
 * (POST then GET). No type here has a user name, password or secret member. The server derives the scope and the target type;
 * the client never sends either. Shapes mirror the Platform API's camelCase JSON (`/api/v1/credential-logins`).
 */

/** The connection types that can have a login (the type card's key). */
export type LoginConnectionType = 'browser' | 'sql-server' | 'mailbox';

/** What the platform says about creating logins from the Console. */
export interface LoginCapabilities {
  /** True when this caller may create a login (permissions only). */
  canAdd: boolean;
  /** A fixed code when canAdd is false, else null. */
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
  /** How many approved (Active) connections use this login. */
  activeConnectionCount?: number;
  /** The login's kind, or null when not stated. */
  kind: LoginKind | null;
  /** The plain label of the kind (SQL login, Website login, Mailbox login, Microsoft 365 app, API credential, Credential). */
  kindLabel: string;
  /** The latest vault check of the login's pair, read with the list (no per-login call). */
  vault: SavedLoginVault;
}

/** The vault state carried by a saved login. */
export interface SavedLoginVault {
  status: VaultCheckStatus;
  result: VaultCheckResult | null;
  checkedAt: string | null;
}

/** The kinds of login the platform stores (the server's CredentialKindRule). */
export type LoginKind = 'UsernamePassword' | 'Microsoft365App' | 'ApiCredential';

/** The body of a New login call. It never carries a value: the server refuses any username, password or secret member (400 LOGIN_VALUES_NOT_ACCEPTED). */
export interface AddLoginInput {
  /** The connection when it exists: its id; the server reads its name, type and mailbox protocol. */
  connectionId?: string;
  /** Before the connection exists (the wizard's Sign-in step, a shared login): its type and name (and a mailbox's protocol). */
  connectionType?: LoginConnectionType;
  connectionName?: string;
  mailboxProtocol?: 'imap' | 'graph';
  loginName: string;
  /** The kind of login; only a kind the connection accepts is allowed (400 LOGIN_KIND_NOT_ACCEPTED). */
  kind: LoginKind;
  /** The project the login belongs to (the caller must be its admin); omit for a shared login. */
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

/** What New login returns: names only. Nothing was written to the vault. */
export interface AddedLogin {
  assetId: string;
  loginName: string;
  targetType: string;
  scopeName: string;
  kind: LoginKind | string;
  /** The logical name the vault team stores the login under. */
  vaultEntryName: string;
  /** The secret field names to store in that entry (for example username, password). */
  fields: string[];
}

/** The state of a login's vault check. */
export type VaultCheckStatus = 'notChecked' | 'Pending' | 'Done' | 'Failed';

/** What a vault check found: Present, Absent or Unknown (never Absent on an error). */
export type VaultCheckResult = 'Present' | 'Absent' | 'Unknown';

/** The latest vault check of a login's pair (`GET .../vault-check`). */
export interface VaultCheckState {
  status: VaultCheckStatus;
  result: VaultCheckResult | null;
  checkedAt: string | null;
  checkId: string | null;
}

/** The login calls. Every method rejects with an `ApiError` (its `code`, `detail` and, for a 400, `field` say what was wrong). */
export interface ICredentialLoginsClient {
  /** Says whether New login is available to this caller. */
  getCapabilities(): Promise<LoginCapabilities>;
  /** Lists the saved logins of one connection type; for a mailbox, `mailboxProtocol` (imap or graph) filters by what the connection accepts. */
  list(connectionType: LoginConnectionType, mailboxProtocol?: 'imap' | 'graph'): Promise<SavedLogin[]>;
  /** Creates a login's Credential asset and scope (201). The platform writes nothing to the vault. */
  add(input: AddLoginInput): Promise<AddedLogin>;
  /** Reads the connections and project links a login signs in to (build-project-connections). */
  getUsage(assetId: string): Promise<LoginUsage>;
  /** Asks the Credential Broker whether the login is in the vault (202). Rejects 429 VAULT_CHECK_RATE_LIMITED when asked too often. */
  requestVaultCheck(assetId: string): Promise<{ checkId: string }>;
  /** Reads the latest vault check of the login. */
  getVaultCheck(assetId: string): Promise<VaultCheckState>;
}
