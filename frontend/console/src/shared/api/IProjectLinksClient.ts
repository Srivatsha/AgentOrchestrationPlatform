/**
 * File: IProjectLinksClient.ts
 * Added 2026-11-26 (build-project-connections A8). The Console's contract for project connection links: which projects may use a
 * connection, the login (a Credential asset) each one signs in with and the data it may read. Lists for a connection and for a
 * project, the choices the Link screen offers, request and change (each needs a second person's approval), the approval view and
 * decisions, withdraw and remove. Shapes mirror the Platform API's camelCase JSON. No member here holds a user name, password,
 * vault path or scope name: a login is shown by its asset name, scope (project or shared) and kind label only.
 */

/** Where a login lives: an asset of the link's project, or a shared (tenant-level) asset. */
export type LinkLoginScope = 'project' | 'shared';

/** A project as a link shows it. */
export interface LinkProject {
  id: string;
  name: string;
}

/** A connection as a project-side row or an approval shows it. */
export interface LinkConnection {
  id: string;
  name: string;
  typeKey: string;
}

/** A login as people see it. `assetId` is null where the caller may not know which asset it is ("Project login"). */
export interface LinkLogin {
  assetId: string | null;
  name: string;
  scope: LinkLoginScope | string;
  kindLabel: string;
}

/** The three states a link row can be in. */
export type LinkStatus = 'Approved' | 'WaitingForApproval' | 'ChangeWaitingForApproval';

/** One link row, as the connection's Projects tab shows it. */
export interface ProjectLinkRow {
  linkId: string;
  /** The project, or null for workflows outside a project. */
  project: LinkProject | null;
  /** Requested or CarriedOver. */
  origin: 'Requested' | 'CarriedOver' | string;
  status: LinkStatus | string;
  login: LinkLogin | null;
  /** all or selected. */
  dataScope: 'all' | 'selected' | string;
  operationCount: number;
  /** The approved revision's Selected operation keys, sorted; empty for All, for a link with no approved revision and for a hidden row. */
  operations: string[];
  /** The revision runs use, or null (also null for a hidden row). */
  approvedRevisionId: string | null;
  pendingRevisionId: string | null;
  /** build-send-email-step: the shown revision's separate "Send email" permission (absent on an older server: false). */
  allowSend?: boolean;
  canChange: boolean;
  canWithdraw: boolean;
  canRemove: boolean;
}

/** One row of a project's Connections tab: the link row plus its connection and what uses it. */
export interface ProjectSideLinkRow extends ProjectLinkRow {
  connection: LinkConnection;
  usedBy: { workflows: number; intakes: number };
}

/** A connection a project may still be linked to. */
export interface LinkableConnection {
  connectionId: string;
  name: string;
  typeKey: string;
  target: string | null;
}

/** One login the picker offers. */
export interface LinkChoiceLogin {
  assetId: string;
  name: string;
  scope: LinkLoginScope | string;
  kindLabel: string;
  /** True for the login the connection itself uses (offered first). */
  isConnectionLogin: boolean;
}

/** One operation the data step offers. */
export interface LinkOperation {
  key: string;
  displayName: string;
  kind: string;
  /** Table, View, Indexed view, Materialized view or Query (build-project-connections-b); absent from an older server. */
  kindLabel?: string | null;
  /** The approval view's data scope rows carry a description and, for a query, what it reads. */
  description?: string | null;
  readsFrom?: string[] | null;
}

/** An item that is in the connection's Draft only: shown disabled in step 2. */
export interface LinkWaitingOperation {
  key: string;
  displayName: string;
  kindLabel: string;
}

/** The Link screen's choices for one (connection, project). */
export interface LinkChoices {
  logins: LinkChoiceLogin[];
  /** The connection's operations; empty for Browser and Mailbox connections (step 2 is skipped). */
  operations: LinkOperation[];
  /** Items waiting for the connection's approval (build-project-connections-b); they cannot be picked yet. */
  waitingOperations?: LinkWaitingOperation[];
  needsLogin: boolean;
  canAddLogin: boolean;
  /** A fixed code (LOGIN_TYPE_NOT_SUPPORTED) when canAddLogin is false, else null. Answered from permissions and the connection type only. */
  addLoginReason: string | null;
  connectionName: string;
  connectionTypeKey: string;
  /** The kind label offered ("SQL login"), or null. */
  offeredKindLabel: string | null;
  /** The kind code a new login for this connection takes (UsernamePassword, Microsoft365App or ApiCredential), or null when the connection takes no login. */
  offeredKind: string | null;
  destination: string | null;
}

/** The body of a request and of a change. */
export interface LinkInput {
  credentialAssetId: string | null;
  dataScope: 'all' | 'selected';
  operations: string[];
  /** build-send-email-step: also allow the project to send email through the connection (a mailbox connection that can send). Omitted means false on a request and "keep the approved value" on a change. */
  allowSend?: boolean;
}

/** What a request or a change answers. */
export interface LinkRequested {
  linkId: string;
  revisionId: string;
  status: string;
}

/** A data scope in the approval view. */
export interface LinkDataScope {
  mode: 'all' | 'selected' | string;
  operations: LinkOperation[];
  totalOperations: number;
}

/** One "That login also reaches" line. */
export interface AlsoReaches {
  connectionName: string;
  projectName: string | null;
  /** link or connection. */
  via: 'link' | 'connection' | string;
}

/** The approval view of one revision. */
export interface LinkRevisionView {
  linkId: string;
  revisionId: string;
  status: string;
  /** Create, ChangeLogin, ChangeData, ChangeLoginAndData or CarriedOver. */
  changeKind: string;
  project: LinkProject | null;
  connection: LinkConnection;
  destination: string | null;
  login: LinkLogin | null;
  /** "Project login of X", "Shared login" or "This connection's own login". */
  loginOrigin: string | null;
  previousLogin: LinkLogin | null;
  dataScope: LinkDataScope;
  previousDataScope: LinkDataScope | null;
  alsoReaches: AlsoReaches[];
  requestedBy: { displayName: string };
  requestedAt: string;
  canApprove: boolean;
  cannotApproveReason: string | null;
  /** The read-only check of the link's login (absent on an older server: treated as not relational). */
  loginCheck?: LinkLoginCheck;
  /** True when the read-only rule stops Approve. */
  approvalBlocked?: boolean;
  approvalBlockedCode?: 'WRITABLE_LOGIN_NOT_ALLOWED' | null;
  /** The plain sentence to show when Approve is blocked. */
  approvalBlockedMessage?: string | null;
  /** build-send-email-step: whether this revision lets the project send email through the connection. */
  allowSend?: boolean;
  /** The approved revision's send permission before this one, or null for a first request. */
  previousAllowSend?: boolean | null;
}

/** The verdict of a link login check. */
export type LinkLoginVerdict = 'readOnly' | 'canWrite' | 'unchecked' | 'notChecked';

/** Why a check cannot be started now. */
export type LinkLoginCannotCheckCode = 'NOT_RELATIONAL' | 'CONNECTION_ARCHIVED' | 'CONNECTION_NOT_ACTIVE' | 'LINK_LOGIN_NOT_AVAILABLE' | 'JOB_OPEN';

/** What the approval view says about the link login's read-only check. */
export interface LinkLoginCheck {
  verdict: LinkLoginVerdict;
  checkedAt: string | null;
  jobOpen: boolean;
  canCheck: boolean;
  cannotCheckCode: LinkLoginCannotCheckCode | null;
}

/** A link login check job as the poll returns it. */
export interface LinkLoginCheckJob {
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Expired';
  outcomeCode: string | null;
  message: string | null;
  checkedAt: string | null;
  verdict: 'readOnly' | 'canWrite' | 'unchecked' | 'none';
}

/** One entry of the approvals queue. */
export interface PendingLink {
  linkId: string;
  revisionId: string;
  changeKind: string;
  project: LinkProject | null;
  connection: LinkConnection;
  login: LinkLogin | null;
  requestedBy: { displayName: string };
  requestedAt: string;
  isOwnRequest: boolean;
}

/** The project link calls. Every method rejects with an `ApiError` (`detail` is the server's plain sentence, `code` the stable code). */
export interface IProjectLinksClient {
  /** The connection side: every link of a connection (404 for a caller with neither connectors.manage nor connectors.publish). */
  listForConnection(connectionId: string): Promise<ProjectLinkRow[]>;
  /** The project side: the project's links with connection and usage. */
  listForProject(projectId: string): Promise<ProjectSideLinkRow[]>;
  /** The connections a project may still be linked to (project admins). */
  listLinkable(projectId: string): Promise<LinkableConnection[]>;
  /** The Link screen's logins and operations; `projectId` null means workflows outside a project (tenant Admin). */
  getChoices(connectionId: string, projectId: string | null): Promise<LinkChoices>;
  /** Requests a new link (201). */
  request(input: LinkInput & { connectionId: string; projectId: string | null }): Promise<LinkRequested>;
  /** Requests a change of a link's login and/or data (200). */
  change(linkId: string, input: LinkInput): Promise<LinkRequested>;
  /** Reads the approval view of a revision (connectors.publish). */
  getRevision(revisionId: string): Promise<LinkRevisionView>;
  /** Starts a read-only check of the revision's login (202); returns the job id. */
  requestLoginCheck(revisionId: string): Promise<{ jobId: string }>;
  /** Reads a login check job. */
  getLoginCheck(revisionId: string, jobId: string): Promise<LinkLoginCheckJob>;
  /** Lists the pending revisions of the tenant (connectors.publish). */
  listPending(): Promise<PendingLink[]>;
  /** Approves a revision (204). */
  approve(revisionId: string, comment?: string): Promise<void>;
  /** Rejects a revision (204). */
  reject(revisionId: string, comment?: string): Promise<void>;
  /** Withdraws a pending revision (204). */
  withdraw(revisionId: string): Promise<void>;
  /** Removes a link (204): it only takes access away, so no approval. */
  remove(linkId: string): Promise<void>;
}
