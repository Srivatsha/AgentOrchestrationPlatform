/**
 * File: IConnectionWizardClient.ts
 * Added 2026-11-19 (build-connection-wizard). The Console's contracts for the connection wizard: the type cards
 * (`GET /api/v1/connection-types`), the one-transaction save, the one approval per connection, draft tool generation,
 * the test with its kinds (reachability, test request, sample request), import by URL, and the credential scope picker of a
 * credential scope (`/api/v1/credential-scopes`). Part B adds the SQL Server details, Test and Discover jobs. The shapes mirror the Gateway's camelCase JSON (ConnectionTypes.cs,
 * WizardModels.cs, ConnectorFrameworkContracts.cs). No type here can hold a secret: a credential is a scope NAME, a
 * proposal holds names and types only, and a preview holds a type skeleton, never a value. Every method rejects with
 * an `ApiError` (a maker-checker refusal is a 403 with code `MAKER_CHECKER`).
 */
import type { ConnectionTest } from './IConnectorFrameworkClient';
import type { MailboxDetails } from './IIntakeClient';

/** The three groups of the Type step, in display order. */
export type ConnectionTypeGroup = 'Databases' | 'Files and storage' | 'Services';

/** One field of a type's Details form. The form is drawn from this, never from per-type code. */
export interface ConnectionFormField {
  name: string;
  label: string;
  /** text, url, integer, select, boolean or credential-scope (a picker over the scope catalogue; the value is a scope NAME). */
  type: string;
  required: boolean;
  defaultValue: string | null;
  options: string[] | null;
  helpText: string | null;
}

/** One way to discover what a connection can read. */
export interface ConnectionDiscoverOption {
  /** sampleRequest, importSpec, importUrl and manual (REST), or an engine's own key. */
  key: string;
  label: string;
  description: string;
}

/** One card of the Type step. A `comingSoon` card has no form, test or discover options and cannot be chosen. */
export interface ConnectionTypeCard {
  typeKey: string;
  displayName: string;
  group: ConnectionTypeGroup | string;
  iconKey: string;
  status: 'available' | 'comingSoon';
  engine: string | null;
  provider: string | null;
  formSchema: { fields: ConnectionFormField[]; jsonSchema: string } | null;
  test: { kind: string; description: string } | null;
  discover: ConnectionDiscoverOption[];
}

/** One operation the user ticked or typed in Discover (WizardOperation). */
export interface WizardOperationInput {
  key: string;
  displayName: string;
  category?: string | null;
  description?: string | null;
  /** GET or HEAD. */
  method: string;
  path: string;
  recordsPath?: string | null;
  parameters?: { name: string; in: 'path' | 'query'; type: string; required: boolean }[];
}

/** The body of the wizard save (create and update). */
export interface WizardSaveInput {
  typeKey: string;
  name: string;
  description?: string;
  /** HTTP types only; a data-engine type (SQL Server) sends its own details block instead. */
  baseUrl?: string;
  credentialTargetType?: string | null;
  credentialScopeName?: string | null;
  maxRecordsPerCall?: number | null;
  parameters?: Record<string, unknown>;
  /** The manifest auth block chosen in Details (type and placement), or omitted for none. */
  auth?: Record<string, unknown>;
  operations?: WizardOperationInput[];
  /** An explicit manifest (an import result), used INSTEAD of generating one from `operations`. */
  manifest?: unknown;
  /** SQL Server: the connection details (no user or password member exists). */
  relational?: RelationalDetails;
  /** Mailbox: the connection details (no secret member exists; the login is a scope NAME). */
  mailbox?: MailboxDetails;
  /** Browser: the start page and how the browser runs (no secret member exists; the login is a scope NAME). */
  browser?: BrowserDetails;
  /** SQL Server: the finished Discover job and the operation keys ticked; sent only on the save after Discover. */
  discovery?: { jobId: string; keys: string[] };
}

/** The typed details of a Browser connection revision (BrowserDetailsInput). The start URL may not have a query string. */
export interface BrowserDetails {
  startUrl: string;
  /** perRun or perNode. */
  sessionMode: string;
  screenshotOnFailure: boolean;
  screenshotPerStep: boolean;
  trace: boolean;
  acceptDownloads: boolean;
}

/** The typed details of a SQL Server connection revision (RelationalDetailsInput / RelationalDetailsRecord). */
export interface RelationalDetails {
  server: string;
  port: number;
  database: string;
  /** Mandatory, Strict or Optional (Development only). */
  encryptMode: string;
  trustServerCertificate: boolean;
  readIntent: boolean;
  /** Default, Custom or Off. */
  costGuardMode: string;
  /** 1 to 10,000 with Custom; null otherwise. */
  costGuardLimit: number | null;
}

/** The write-right warning codes of a finished relational Test. */
export type RelationalWarningCode = 'LOGIN_CAN_WRITE' | 'LOGIN_CAN_ALTER' | 'LOGIN_CAN_EXECUTE' | 'LOGIN_IS_SYSADMIN' | 'LOGIN_CAN_REACH_OTHER_DATABASES' | 'LOGIN_RIGHTS_UNKNOWN';

/** One table or view a Discover job proposes. */
export interface RelationalProposedItem {
  /** The operation key a tick generates. */
  key: string;
  displayName: string;
  schema: string;
  object: string;
  columnCount: number;
  description: string;
  /** table, view, indexedView or materializedView when the server sends it (build-project-connections-b); absent from an older server. */
  objectKind?: string | null;
}

/** A relational Test or Discover job as the wizard reads it (RelationalJobView). */
export interface RelationalJob {
  jobId: string;
  connectionId: string;
  revisionId: string;
  kind: 'Test' | 'Introspection' | string;
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Expired' | string;
  /** OK or a stable code, once finished. */
  outcomeCode: string | null;
  message: string | null;
  warningCodes: string[];
  elapsedMs: number | null;
  objectCount: number | null;
  columnCount: number | null;
  truncated: boolean | null;
  items: RelationalProposedItem[] | null;
  /** Only on a finished LOGIN_REFUSED job: whether the login is bound to this server under the destination rule (advice; the Broker decides). NotListed means not submitted or approved for another server; NoAllowedHosts is retired. */
  hostDecision?: 'Listed' | 'NotListed' | 'NoAllowedHosts' | 'Unknown' | string | null;
}

/** What a wizard save returns. */
export interface WizardSaveResult {
  connectionId: string;
  revisionId: string;
  definitionId: string;
  definitionVersionId: string | null;
  revisionRowVersion: string;
  created: boolean;
  /** True when the credential scope is already approved for exactly this Draft's destination, so Test and Discover need no early submission (advice; the Broker decides). Absent from older servers. */
  credentialApprovedForDestination?: boolean;
}

/** A submission row. */
export interface SubmissionRecord {
  submissionId: string;
  connectionId: string;
  revisionId: string;
  definitionVersionId: string | null;
  manifestSha256: string;
  revisionSha256: string;
  submittedBy: string;
  submittedAt: string;
  status: 'Pending' | 'Approved' | 'Superseded' | 'Withdrawn' | string;
  decidedBy: string | null;
  decidedAt: string | null;
}

/** One operation of the generated definition with its change. */
export interface OperationDiff {
  key: string;
  method: string;
  path: string;
  change: 'added' | 'removed' | 'changed' | 'unchanged' | string;
  /** Relational rows only (build-project-connections-b): what the item is and, for a query, everything the approver reads. All absent or null for HTTP rows. */
  kind?: string | null;
  objectKind?: string | null;
  schemaObject?: string | null;
  /** The plain label of the kind (Table, View, Indexed view, Materialized view, Query). */
  kindLabel?: string | null;
  displayName?: string | null;
  description?: string | null;
  /** The query text, only for callers who hold connectors.manage or connectors.publish. */
  sql?: string | null;
  readsFrom?: string[] | null;
  parameters?: { name: string; type: string; required: boolean; sensitive?: boolean }[] | null;
  columns?: { name: string; type: string; sensitive?: boolean }[] | null;
  /** When this exact query was last test-run successfully, or null for never. */
  testedAt?: string | null;
  /** A table that gains columns under its key: which, and how many project links picked it. */
  columnsAdded?: { columns: string[]; linkCount: number } | null;
  /** A removed row: the tools pinned to a version that still holds the key. */
  pinnedTools?: { name: string; version: number }[] | null;
}

/** The generated definition as the approver sees it. */
export interface DefinitionDiff {
  kind: 'new' | 'changed' | 'unchanged' | 'none' | string;
  authBefore: string | null;
  authAfter: string | null;
  operations: OperationDiff[];
  manifestJson: string;
}

/** One changed field of the revision. */
export interface RevisionChange {
  field: string;
  before: string | null;
  after: string | null;
}

/** The line about the credential the approver reads. */
export interface CredentialLine {
  scope: string | null;
  host: string | null;
  /** listed, notListed, noAllowedHosts (legacy) or noCredential. */
  hostStatus: 'listed' | 'notListed' | 'noAllowedHosts' | 'noCredential' | string;
  text: string;
  /** True when the server's shared binding rule says the scope is already approved for exactly this destination (information only; approval stays required). */
  serverApproved?: boolean;
  /** When the login was replaced while approved connections used it (UTC), or null/absent. */
  loginReplacedAt?: string | null;
  /** Display name of who replaced it. */
  loginReplacedByName?: string | null;
  /** build-project-connections: where the submitted login comes from ("Project login of X", "Shared login"), or null/absent. */
  loginOrigin?: string | null;
  /** How many project links use the current login and stop when this revision is approved (0 or absent when none). */
  projectLinksAffected?: number;
  /** The plain sentence for projectLinksAffected, or null/absent. */
  projectLinksText?: string | null;
}

/** Whether the calling user can approve a submission now, and if not, why and who could (computed by the server for the caller). */
export interface ApprovalGuidance {
  canApprove: boolean;
  /** CAN_APPROVE, CAN_APPROVE_OWN (the caller is the maker and the tenant allows self-approval), NOT_PENDING, NO_PUBLISH_PERMISSION, MAKER (the caller prepared or submitted it), AWAITING_DISCOVERY, CHANGED_SINCE_SUBMITTED or NO_ELIGIBLE_APPROVER. */
  reasonCode: string;
  /** True when approving would be a self-approval (the caller is the maker and the tenant does not require a second person). Absent from an older server. */
  selfApproval?: boolean;
  /** A ready plain sentence to show beside a disabled Approve. */
  reason: string;
  /** Display names of tenant users who hold connectors.publish and are not the maker. */
  eligibleApprovers: string[];
  /** True when nobody in the tenant can approve it. */
  noEligibleApprover: boolean;
}

/** The first project link a maker asked for together with the connection (build-simple-approvals). */
export interface SubmissionLink {
  linkId: string;
  revisionId: string;
  /** The project, or null when the caller may not know it. */
  projectId: string | null;
  projectName: string | null;
  status: 'Pending' | 'Approved' | 'Withdrawn' | string;
  /** The login's asset id, or null for a connection that uses no login. */
  assetId: string | null;
  targetType: string | null;
  scopeName: string | null;
  dataScope: 'All' | 'Selected' | string;
  /** The picked item keys for a Selected scope; empty for All. */
  operations: string[];
}

/** The optional project link sent with a submit (build-simple-approvals). */
export interface SubmitLinkInput {
  projectId: string;
  credentialAssetId: string | null;
  dataScope: 'all' | 'selected';
  operations: string[];
}

/** The approver's view of one submission. */
export interface SubmissionView {
  submission: SubmissionRecord;
  changedSinceSubmitted: boolean;
  definition: DefinitionDiff;
  revision: RevisionChange[];
  credential: CredentialLine;
  /** True while a SQL Server revision still holds the pending_discovery placeholder: the approver waits for Discover. */
  awaitingDiscovery?: boolean;
  /** False means Approve is refused (for example awaiting Discover); the Approve button is hidden or disabled. */
  readyForApproval?: boolean;
  /** Whether the caller can approve, and why not (starter agents 2). Absent from an older server: the panel falls back to its own rules. */
  approval?: ApprovalGuidance;
  /** The project link submitted with the connection (build-simple-approvals), or null/absent when none: one Approve approves both. */
  link?: SubmissionLink | null;
  /** User ids of everyone who saved any part, plus the submitter (display only; they are no longer barred from approving). */
  contributors: string[];
  /** The submitter's display name ("Unknown user" when not a member of this tenant). */
  submitterName?: string;
  /** The same people as `contributors`, in the same order, with display names. */
  contributorNames?: { userId: string; displayName: string }[];
  manifestSha256: string;
  revisionSha256: string;
  /** The token the approval sends as If-Match. */
  revisionRowVersion: string;
  /** build-project-connections-b: the latest check of what the login can change, or null when never checked. */
  writeRights?: { checked: boolean; loginCanWrite: boolean; checkedAt: string | null } | null;
  /** True when approving is refused because the login can change data or was never checked. */
  queryApprovalBlocked?: boolean;
  /** WRITABLE_LOGIN_NOT_ALLOWED or null. */
  queryApprovalBlockedCode?: string | null;
  /** The plain sentence for a blocked approval. */
  queryApprovalBlockedMessage?: string | null;
  queriesAdded?: number;
  queriesRemoved?: number;
  itemsAdded?: number;
}

/** One draft tool made from a connection operation. */
export interface DraftToolResult {
  toolId: string;
  toolVersionId: string;
  name: string;
  operationKey: string;
}

/** The kinds of test the wizard requests. */
export type WizardTestKind = 'reachability' | 'testRequest' | 'sampleRequest' | 'browserOpen';

/** A test request body. */
export interface WizardTestRequest {
  revisionId?: string;
  kind: WizardTestKind;
  /** GET (default) or HEAD. */
  method?: 'GET' | 'HEAD';
  /** For testRequest: a path under the base URL. */
  path?: string;
  /** For sampleRequest: a URL under the base URL. */
  url?: string;
}

/** A test as the wizard reads it: the framework's test plus the wizard's extra fields. */
export type WizardTest = ConnectionTest;

/** The state of an import-by-URL job. */
export interface SpecImportJob {
  jobId: string;
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Expired' | string;
  requestedAt: string;
  completedAt: string | null;
  outcomeCode: string | null;
  manifestJson: string | null;
  title: string | null;
  serverUrl: string | null;
  authType: string | null;
  warnings: string[];
  skipped: { name: string; reason: string }[];
}

/** What a file import preview returns: nothing is stored (ConnectorImportPreview). */
export interface ImportPreview {
  manifestJson: string;
  hint: { baseUrl: string | null; authType: string | null };
  skipped: { name: string; reason: string }[];
  warnings: string[];
}

/** The connection wizard's server calls. */
export interface IConnectionWizardClient {
  /** The ordered type cards. */
  listTypes(): Promise<ConnectionTypeCard[]>;
  /** Creates a connection with its owned definition and Draft revision in one transaction. */
  create(input: WizardSaveInput): Promise<WizardSaveResult>;
  /** Saves the same again. */
  update(connectionId: string, input: WizardSaveInput): Promise<WizardSaveResult>;
  /** Requests a test of the Draft (202). 409 while open, 429 `TEST_RATE_LIMITED`. */
  requestTest(connectionId: string, body: WizardTestRequest): Promise<WizardTest>;
  /** Reads a test. */
  getTest(connectionId: string, testId: string): Promise<WizardTest>;
  /** Checks a spec file's text and returns the proposal WITHOUT storing anything (`POST import/preview`). 400 with the parser's code, 413 too large. */
  previewImport(format: 'openapi' | 'postman' | 'manifest', content: string): Promise<ImportPreview>;
  /** Queues an import of a spec by URL (202). */
  importByUrl(input: { format: 'openapi' | 'postman'; url: string; connectionId?: string }): Promise<SpecImportJob>;
  /** Reads an import job. */
  getImportJob(jobId: string): Promise<SpecImportJob>;
  /** Submits the Draft for the one approval, optionally with the connection's first project link (refusals carry a `code`: PROJECT_ADMIN_REQUIRED, LINK_TARGET_NOT_FOUND, LOGIN_REQUIRED, LOGIN_KIND_NOT_ACCEPTED, DATA_SCOPE_INVALID, OPERATION_UNKNOWN, LINK_RATE_LIMITED, LINK_UNAVAILABLE). */
  submit(connectionId: string, link?: SubmitLinkInput): Promise<SubmissionRecord>;
  /** The newest submission's review view, or null when the connection never had one. */
  getLatestSubmission(connectionId: string): Promise<SubmissionView | null>;
  /** Reads one submission's review view. */
  getSubmission(submissionId: string): Promise<SubmissionView>;
  /** Approves with If-Match (the view's `revisionRowVersion`) and the echoed hashes; the maker is refused with code MAKER_CHECKER unless the tenant does not require a second person. Approving also approves the tied link. */
  approve(submissionId: string, echo: { rowVersion: string; manifestSha256: string; revisionSha256: string }): Promise<void>;
  /** Withdraws a Pending submission. */
  withdraw(submissionId: string): Promise<void>;
  /** SQL Server: reads the details of a revision (404 when it has none). */
  getRelationalDetails(connectionId: string, revisionId: string): Promise<RelationalDetails>;
  /** SQL Server: saves the Draft revision's details (409 NO_DRAFT_REVISION, NOT_RELATIONAL or DETAILS_FROZEN). */
  putRelationalDetails(connectionId: string, details: RelationalDetails): Promise<RelationalDetails>;
  /** SQL Server: requests a Test or Discover job (202). 409 while one is open, 429 `TEST_RATE_LIMITED`. */
  requestRelationalJob(connectionId: string, kind: 'test' | 'discover'): Promise<RelationalJob>;
  /** SQL Server: reads a job. */
  getRelationalJob(connectionId: string, jobId: string): Promise<RelationalJob>;
  /** Generates draft tools for the chosen operations of an APPROVED connection (409 CONNECTION_NOT_APPROVED before). */
  generateDraftTools(connectionId: string, input: { projectId?: string; operationKeys?: string[] }): Promise<DraftToolResult[]>;
}

/** One catalog credential scope for the credential picker. */
export interface CredentialScope {
  targetType: string;
  scopeName: string;
  /** Deprecated: the allowed-hosts feature is gone; the server still returns it. Not used by the Console. */
  isBound: boolean;
  warning: string | null;
  activeConnectionCount: number;
  /** Deprecated: always empty (the allowed-hosts feature is gone). */
  allowedHosts: never[];
}

/** The credential scope picker. */
export interface ICredentialScopesClient {
  /** Lists the scopes (connectors.manage). */
  list(targetType?: string): Promise<CredentialScope[]>;
}
